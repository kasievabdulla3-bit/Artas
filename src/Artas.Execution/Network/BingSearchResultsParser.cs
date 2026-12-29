using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Artas.Execution.Network;

internal static partial class BingSearchResultsParser
{
    public static IReadOnlyList<BingSearchResult> Parse(string html, int maxResults)
    {
        var results = new List<BingSearchResult>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var inResults = false;
        var inH2 = false;
        AnchorState? anchor = null;
        StringBuilder? snippet = null;
        var position = 0;
        while (position < html.Length)
        {
            var open = html.IndexOf('<', position);
            if (open < 0)
            {
                break;
            }

            if (open > position && inResults)
            {
                AppendData(html[position..open], anchor, snippet);
            }

            if (html.AsSpan(open).StartsWith("<!--", StringComparison.Ordinal))
            {
                var endComment = html.IndexOf("-->", open + 4, StringComparison.Ordinal);
                position = endComment < 0 ? html.Length : endComment + 3;
                continue;
            }

            var close = FindTagEnd(html, open + 1);
            if (close < 0)
            {
                break;
            }

            var markup = html[(open + 1)..close];
            position = close + 1;
            if (markup.Length == 0 || markup[0] is '!' or '?')
            {
                continue;
            }

            var endTag = markup[0] == '/';
            var nameStart = endTag ? 1 : 0;
            var nameLength = 0;
            while (nameStart + nameLength < markup.Length && char.IsLetterOrDigit(markup[nameStart + nameLength]))
            {
                nameLength++;
            }

            if (nameLength == 0)
            {
                continue;
            }

            var tag = markup.Substring(nameStart, nameLength).ToLowerInvariant();
            if (!endTag && tag is "script" or "style" or "noscript" or "template" or "svg" or "canvas" or "iframe" or "object")
            {
                var closing = IndexOfClosingTag(html, tag, close + 1);
                var closingEnd = closing >= 0 ? FindTagEnd(html, closing + 2 + tag.Length) : -1;
                position = closingEnd >= 0 ? closingEnd + 1 : html.Length;
                continue;
            }

            if (!endTag && tag == "ol" && string.Equals(ExtractAttribute(markup, "id"), "b_results", StringComparison.Ordinal))
            {
                inResults = true;
                continue;
            }

            if (!inResults)
            {
                continue;
            }

            if (endTag)
            {
                if (tag == "a" && anchor is not null)
                {
                    var title = Normalize(anchor.Text.ToString(), 140);
                    var target = DecodeResultUrl(anchor.Href);
                    if (title.Length != 0 && target is not null && seen.Add(target.AbsoluteUri))
                    {
                        results.Add(new BingSearchResult(title, target.AbsoluteUri, string.Empty));
                    }

                    anchor = null;
                }
                else if (tag == "h2")
                {
                    inH2 = false;
                }
                else if (tag == "p" && snippet is not null)
                {
                    var text = Normalize(snippet.ToString(), 220);
                    text = ReadMoreSuffixRegex().Replace(text, string.Empty).Trim();
                    if (results.Count != 0 && text.Length != 0 && results[^1].Snippet.Length == 0)
                    {
                        results[^1] = results[^1] with { Snippet = text };
                    }

                    snippet = null;
                }
                else if (tag == "ol")
                {
                    inResults = false;
                }

                continue;
            }

            if (tag == "h2")
            {
                inH2 = true;
            }
            else if (tag == "a" && inH2 && anchor is null)
            {
                var href = ExtractAttribute(markup, "href");
                anchor = href.Length == 0 ? null : new AnchorState(WebUtility.HtmlDecode(href), new StringBuilder());
            }
            else if (tag == "p" && results.Count != 0 && results[^1].Snippet.Length == 0 && snippet is null)
            {
                snippet = new StringBuilder();
            }
        }

        return results.Count <= maxResults ? results : results.Take(maxResults).ToList();
    }

    private static void AppendData(string data, AnchorState? anchor, StringBuilder? snippet)
    {
        var decoded = WebUtility.HtmlDecode(data);
        if (anchor is not null)
        {
            anchor.Text.Append(decoded);
        }
        else
        {
            snippet?.Append(decoded);
        }
    }

    private static Uri? DecodeResultUrl(string href)
    {
        if (href.Length == 0 || href.Length > 3000 || !Uri.TryCreate(href, UriKind.Absolute, out var initial))
        {
            return null;
        }

        var target = initial.AbsoluteUri;
        if ((initial.Host.Equals("bing.com", StringComparison.OrdinalIgnoreCase) || initial.Host.EndsWith(".bing.com", StringComparison.OrdinalIgnoreCase)) && initial.AbsolutePath.StartsWith("/ck/", StringComparison.OrdinalIgnoreCase))
        {
            var encoded = QueryParameter(initial.Query, "u");
            if (encoded is null || !encoded.StartsWith("a1", StringComparison.Ordinal))
            {
                return null;
            }

            try
            {
                var blob = encoded[2..].Replace('-', '+').Replace('_', '/');
                blob += new string('=', (4 - blob.Length % 4) % 4);
                target = Encoding.UTF8.GetString(Convert.FromBase64String(blob));
            }
            catch (FormatException)
            {
                return null;
            }
        }

        if (!WebUrlSecurity.TryNormalize(target, out var safe, out _) || safe!.AbsoluteUri.Length > 2000 || WebUrlSecurity.IsObviouslyLocalOrPrivateHost(safe.Host))
        {
            return null;
        }

        return safe;
    }

    private static string? QueryParameter(string query, string name)
    {
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length == 2 && string.Equals(Uri.UnescapeDataString(parts[0].Replace('+', ' ')), name, StringComparison.OrdinalIgnoreCase))
            {
                return Uri.UnescapeDataString(parts[1].Replace('+', ' '));
            }
        }

        return null;
    }

    private static string ExtractAttribute(string markup, string name)
    {
        var match = AttributeRegex().Match(markup);
        while (match.Success)
        {
            if (string.Equals(match.Groups["name"].Value, name, StringComparison.OrdinalIgnoreCase))
            {
                return match.Groups["double"].Success ? match.Groups["double"].Value : match.Groups["single"].Success ? match.Groups["single"].Value : match.Groups["bare"].Value;
            }

            match = match.NextMatch();
        }

        return string.Empty;
    }

    private static int IndexOfClosingTag(string html, string tag, int start)
    {
        var needle = "</" + tag;
        var position = start;
        while (position < html.Length)
        {
            var found = html.IndexOf(needle, position, StringComparison.OrdinalIgnoreCase);
            if (found < 0)
            {
                return -1;
            }

            var after = found + needle.Length;
            if (after >= html.Length || html[after] is '>' or '/' or '\t' or '\n' or '\f' or '\r' or ' ')
            {
                return found;
            }

            position = found + 1;
        }

        return -1;
    }

    private static int FindTagEnd(string html, int start)
    {
        var quote = '\0';
        for (var index = start; index < html.Length; index++)
        {
            var character = html[index];
            if (quote != '\0')
            {
                if (character == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            if (character is '\'' or '"')
            {
                quote = character;
            }
            else if (character == '>')
            {
                return index;
            }
        }

        return -1;
    }

    private static string Normalize(string text, int maxChars)
    {
        var compact = WhitespaceRegex().Replace(text.Replace('\u00a0', ' '), " ").Trim();
        var builder = new StringBuilder(Math.Min(compact.Length, maxChars));
        foreach (var character in compact)
        {
            if (builder.Length >= maxChars)
            {
                break;
            }

            builder.Append(char.IsControl(character) || character == '\x7f' ? '�' : character);
        }

        return builder.ToString();
    }

    private sealed record AnchorState(string Href, StringBuilder Text);

    [GeneratedRegex("(?:^|\\s)(?<name>[A-Za-z][A-Za-z0-9_-]*)\\s*=\\s*(?:\"(?<double>[^\"]*)\"|'(?<single>[^']*)'|(?<bare>[^\\s>]+))", RegexOptions.NonBacktracking)]
    private static partial Regex AttributeRegex();

    [GeneratedRegex("\\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex("\\s*Read more\\s*$", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex ReadMoreSuffixRegex();
}

internal sealed record BingSearchResult(string Title, string Url, string Snippet);
