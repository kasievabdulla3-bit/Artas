using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Artas.Execution.Network;

internal static partial class HtmlVisibleTextExtractor
{
    private static readonly HashSet<string> SkipTags = new(StringComparer.Ordinal)
    {
        "script", "style", "noscript", "template", "svg", "canvas", "iframe", "object", "embed",
    };
    private static readonly HashSet<string> BlockTags = new(StringComparer.Ordinal)
    {
        "address", "article", "aside", "blockquote", "br", "div", "dl", "dt", "dd", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hr", "li", "main", "nav", "ol", "p", "pre", "section", "table", "td", "th", "tr", "ul",
    };

    public static HtmlVisibleExtraction Extract(string html, Uri baseUri, int maxLinks = 8)
    {
        var text = new StringBuilder(Math.Min(html.Length, 32768));
        var titleParts = new StringBuilder(256);
        var links = new List<HtmlLink>();
        var contactLinks = new List<HtmlLink>();
        var seenLinks = new HashSet<string>(StringComparer.Ordinal);
        var seenContactLinks = new HashSet<string>(StringComparer.Ordinal);
        var skipDepth = 0;
        var inTitle = false;
        AnchorState? anchor = null;
        var position = 0;
        while (position < html.Length)
        {
            var open = html.IndexOf('<', position);
            if (open < 0)
            {
                AppendData(html[position..], ref inTitle, skipDepth, text, titleParts, anchor);
                break;
            }

            if (open > position)
            {
                AppendData(html[position..open], ref inTitle, skipDepth, text, titleParts, anchor);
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
            if (!endTag && tag is "script" or "style")
            {
                var closing = IndexOfClosingTag(html, tag, close + 1);
                var closingEnd = closing >= 0 ? FindTagEnd(html, closing + 2 + tag.Length) : -1;
                position = closingEnd >= 0 ? closingEnd + 1 : html.Length;
                continue;
            }

            if (endTag)
            {
                if (SkipTags.Contains(tag) && skipDepth != 0)
                {
                    skipDepth--;
                }
                else if (tag == "title")
                {
                    inTitle = false;
                }
                else if (tag == "a" && anchor is not null)
                {
                    AddLink(links, seenLinks, contactLinks, seenContactLinks, anchor, baseUri, maxLinks);
                    anchor = null;
                }
                else if (BlockTags.Contains(tag))
                {
                    text.Append('\n');
                }

                continue;
            }

            if (SkipTags.Contains(tag))
            {
                skipDepth++;
            }
            else if (tag == "title")
            {
                inTitle = true;
            }
            else if (tag == "a" && skipDepth == 0)
            {
                var href = ExtractHref(markup);
                anchor = href.Length == 0 ? null : new AnchorState(href, new StringBuilder());
            }
            else if (BlockTags.Contains(tag))
            {
                text.Append('\n');
            }
        }

        return new HtmlVisibleExtraction(NormalizeText(text.ToString()), NormalizeInline(titleParts.ToString(), 160), links, contactLinks);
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

    private static void AppendData(string data, ref bool inTitle, int skipDepth, StringBuilder text, StringBuilder titleParts, AnchorState? anchor)
    {
        var decoded = WebUtility.HtmlDecode(data);
        if (inTitle)
        {
            titleParts.Append(decoded);
            return;
        }

        if (skipDepth == 0)
        {
            text.Append(decoded);
            anchor?.Text.Append(decoded);
        }
    }

    private static void AddLink(List<HtmlLink> links, HashSet<string> seen, List<HtmlLink> contactLinks, HashSet<string> seenContacts, AnchorState anchor, Uri baseUri, int maxLinks)
    {
        if (!Uri.TryCreate(baseUri, anchor.Href, out var joined))
        {
            return;
        }

        var label = NormalizeInline(anchor.Text.ToString(), 90);
        if (joined.Scheme is "mailto" or "tel")
        {
            if (contactLinks.Count >= 8 || joined.AbsoluteUri.Length > 300 || seenContacts.Contains(joined.AbsoluteUri))
            {
                return;
            }

            if (label.Length == 0)
            {
                label = joined.Scheme;
            }

            seenContacts.Add(joined.AbsoluteUri);
            contactLinks.Add(new HtmlLink(label, joined.AbsoluteUri));
            return;
        }

        if (links.Count >= maxLinks)
        {
            return;
        }

        if (!WebUrlSecurity.TryNormalize(joined.AbsoluteUri, out var safe, out _) || seen.Contains(safe!.AbsoluteUri))
        {
            return;
        }

        if (label.Length == 0)
        {
            label = safe!.Host;
        }

        seen.Add(safe!.AbsoluteUri);
        links.Add(new HtmlLink(label, safe.AbsoluteUri));
    }

    private static string ExtractHref(string markup)
    {
        var match = HrefRegex().Match(markup);
        if (!match.Success)
        {
            return string.Empty;
        }

        return WebUtility.HtmlDecode(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value).Trim();
    }

    private static string NormalizeInline(string text, int maxChars)
    {
        var compact = WhitespaceRegex().Replace(text, " ").Trim();
        return compact.Length <= maxChars ? compact : compact[..maxChars];
    }

    private static string NormalizeText(string raw)
    {
        var builder = new StringBuilder(raw.Length);
        foreach (var character in raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Replace('\u00a0', ' '))
        {
            if (character == '\n' || character == '\t' || character == ' ')
            {
                builder.Append(character);
            }
            else if (!char.IsControl(character) && character != '\x7f')
            {
                builder.Append(character);
            }
            else
            {
                builder.Append(' ');
            }
        }

        var text = builder.ToString();
        text = HorizontalWhitespaceRegex().Replace(text, " ");
        text = SpaceBeforeNewlineRegex().Replace(text, "\n");
        text = ExcessNewlineRegex().Replace(text, "\n\n");
        return text.Trim();
    }

    private sealed record AnchorState(string Href, StringBuilder Text);

    [GeneratedRegex("\\bhref\\s*=\\s*(?:\"([^\"]*)\"|'([^']*)'|([^\\s>]+))", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex HrefRegex();

    [GeneratedRegex("\\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex("[ \\t]+")]
    private static partial Regex HorizontalWhitespaceRegex();

    [GeneratedRegex(" *\\n *")]
    private static partial Regex SpaceBeforeNewlineRegex();

    [GeneratedRegex("\\n{3,}")]
    private static partial Regex ExcessNewlineRegex();
}

internal sealed record HtmlVisibleExtraction(string Text, string Title, IReadOnlyList<HtmlLink> Links, IReadOnlyList<HtmlLink> ContactLinks);

public sealed record HtmlLink(string Label, string Url);
