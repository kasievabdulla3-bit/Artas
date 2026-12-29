using Artas.Core.Security;

namespace Artas.Execution.Network;

internal static class WebpageTextSearcher
{
    public const int MaxSnippets = 5;
    public const int MaxCountedMatches = 100;
    private const int SnippetContextChars = 110;

    public static WebpageTextSearchResult Search(string visibleText, string query)
    {
        var snippets = new List<string>(MaxSnippets);
        var count = 0;
        var capped = false;
        var position = 0;
        while (position <= visibleText.Length - query.Length)
        {
            var index = visibleText.IndexOf(query, position, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                break;
            }

            if (count < MaxCountedMatches)
            {
                count++;
            }
            else
            {
                capped = true;
            }

            if (snippets.Count < MaxSnippets)
            {
                var start = Math.Max(0, index - SnippetContextChars);
                var end = Math.Min(visibleText.Length, index + query.Length + SnippetContextChars);
                var snippet = visibleText[start..end];
                var prefix = start > 0 ? "…" : string.Empty;
                var suffix = end < visibleText.Length ? "…" : string.Empty;
                snippets.Add(prefix + ExternalTextSanitizer.SanitizeSingleLine(snippet, 260) + suffix);
            }

            position = index + Math.Max(1, query.Length);
        }

        return new WebpageTextSearchResult(count, capped, snippets);
    }
}

internal sealed record WebpageTextSearchResult(int MatchCount, bool CountIsCapped, IReadOnlyList<string> Snippets);
