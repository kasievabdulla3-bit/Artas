using System.Text;
using System.Text.Json;
using Artas.Core.Privacy;
using Artas.Execution.Network;

namespace Artas.Execution.Tools;

internal static class ResearchEvidenceCollector
{
    public const int SourceCount = 3;
    public const int PageCount = 2;
    private static readonly TimeSpan TotalBudget = TimeSpan.FromSeconds(18);

    public static async Task<ResearchEvidence> CollectAsync(string topic, PrivacyGateway privacyGateway, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + TotalBudget;
        var wikipediaTask = TryReadWikipediaAsync(topic, privacyGateway, deadline, cancellationToken);
        var searchTask = SearchSafelyAsync(topic, privacyGateway, deadline, cancellationToken);
        await Task.WhenAll(wikipediaTask, searchTask).ConfigureAwait(false);
        var wikipedia = wikipediaTask.Result;
        var search = searchTask.Result;
        if (search.Error is not null && wikipedia is null)
        {
            return ResearchEvidence.Failure(search.Error);
        }

        var items = new List<BingSearchResult>();
        if (wikipedia is not null)
        {
            items.Add(wikipedia.Item);
        }

        if (search.Error is null)
        {
            items.AddRange(search.Results);
        }

        items = items.DistinctBy(item => item.Url, StringComparer.OrdinalIgnoreCase).Take(SourceCount).ToList();
        var pages = new List<ResearchPage>();
        if (wikipedia is not null)
        {
            pages.Add(wikipedia.Page);
        }

        var pageErrors = new List<string>();
        var firstWave = items.Where(item => wikipedia is null || item.Url != wikipedia.Item.Url).Take(PageCount - pages.Count).Select(item => ReadResultPageAsync(item, deadline, privacyGateway, cancellationToken)).ToArray();
        var initialReads = await Task.WhenAll(firstWave).ConfigureAwait(false);
        CollectPages(initialReads, pages, pageErrors);
        foreach (var item in items.Where(item => wikipedia is null || item.Url != wikipedia.Item.Url).Skip(firstWave.Length))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (pages.Count >= PageCount || DateTime.UtcNow >= deadline)
            {
                break;
            }

            var read = await ReadResultPageAsync(item, deadline, privacyGateway, cancellationToken).ConfigureAwait(false);
            CollectPages([read], pages, pageErrors);
        }

        return new ResearchEvidence(items, pages, pageErrors, null);
    }

    private static async Task<WebSearchExecution> SearchSafelyAsync(string topic, PrivacyGateway privacyGateway, DateTime deadline, CancellationToken cancellationToken)
    {
        try
        {
            return await SearchWebResultsToolAction.SearchAsync(topic, SourceCount, privacyGateway, cancellationToken, deadline).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or ArgumentException or OperationCanceledException or TimeoutException)
        {
            return WebSearchExecution.Failure("Structured web search was unavailable.");
        }
    }

    private static async Task<WikipediaEvidence?> TryReadWikipediaAsync(string topic, PrivacyGateway privacyGateway, DateTime deadline, CancellationToken cancellationToken)
    {
        if (DateTime.UtcNow >= deadline || topic.Length > 120)
        {
            return null;
        }

        try
        {
            var searchEndpoint = new Uri("https://ru.wikipedia.org/w/api.php?action=opensearch&limit=1&namespace=0&format=json&search=" + Uri.EscapeDataString(topic));
            privacyGateway.RecordExternalTransmission(topic, "ru.wikipedia.org", "wikipedia_topic_lookup", "bounded public GET without cookies/POST");
            var searchResource = await BoundedWebFetcher.FetchAsync(searchEndpoint, approvedPrivateOrigin: false, 128 * 1024, cancellationToken, deadline).ConfigureAwait(false);
            if (searchResource.Body is null)
            {
                return null;
            }

            using var searchDocument = JsonDocument.Parse(searchResource.Body);
            var root = searchDocument.RootElement;
            if (root.GetArrayLength() < 4 || root[1].GetArrayLength() == 0 || root[3].GetArrayLength() == 0)
            {
                return null;
            }

            var articleTitle = root[1][0].GetString();
            var articleUrl = root[3][0].GetString();
            if (string.IsNullOrWhiteSpace(articleTitle) || string.IsNullOrWhiteSpace(articleUrl) || articleTitle.Length > 160)
            {
                return null;
            }

            var summaryEndpoint = new Uri("https://ru.wikipedia.org/api/rest_v1/page/summary/" + Uri.EscapeDataString(articleTitle.Replace(' ', '_')));
            privacyGateway.RecordExternalTransmission(articleTitle, "ru.wikipedia.org", "wikipedia_summary", "bounded public GET without cookies/POST");
            var summaryResource = await BoundedWebFetcher.FetchAsync(summaryEndpoint, approvedPrivateOrigin: false, 256 * 1024, cancellationToken, deadline).ConfigureAwait(false);
            if (summaryResource.Body is null)
            {
                return null;
            }

            using var summaryDocument = JsonDocument.Parse(summaryResource.Body);
            var summary = summaryDocument.RootElement;
            var title = summary.TryGetProperty("title", out var titleElement) ? titleElement.GetString() : articleTitle;
            var extract = summary.TryGetProperty("extract", out var extractElement) ? extractElement.GetString() : null;
            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(extract))
            {
                return null;
            }

            title = title.Trim()[..Math.Min(title.Trim().Length, 160)];
            extract = string.Join(' ', extract.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim();
            if (extract.Length < 80)
            {
                return null;
            }

            var item = new BingSearchResult(title, articleUrl, extract[..Math.Min(700, extract.Length)]);
            var page = new WebPageReadResult(new Uri(articleUrl), title, extract[..Math.Min(5000, extract.Length)], [], [], null);
            return new WikipediaEvidence(item, new ResearchPage(item, page));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or HttpRequestException or IOException or ArgumentException)
        {
            return null;
        }
    }

    private static async Task<ResearchPageRead> ReadResultPageAsync(BingSearchResult item, DateTime deadline, PrivacyGateway privacyGateway, CancellationToken cancellationToken)
    {
        if (!WebUrlSecurity.TryNormalize(item.Url, out var pageUri, out _))
        {
            return new ResearchPageRead(item, WebPageReadResult.Failure("Search result URL was not safely normalized."));
        }

        try
        {
            var page = await FetchWebpageToolAction.ReadPageAsync(pageUri!, 5000, approvedPrivateOrigin: false, privacyGateway, cancellationToken, deadline).ConfigureAwait(false);
            return new ResearchPageRead(item, page);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or ArgumentException or DecoderFallbackException or System.Security.Authentication.AuthenticationException or OperationCanceledException)
        {
            return new ResearchPageRead(item, WebPageReadResult.Failure("Page reading failed safely: " + ex.Message));
        }
    }

    private static void CollectPages(IReadOnlyList<ResearchPageRead> reads, List<ResearchPage> pages, List<string> pageErrors)
    {
        foreach (var read in reads)
        {
            if (read.Page.Error is null)
            {
                pages.Add(new ResearchPage(read.Item, read.Page));
            }
            else
            {
                pageErrors.Add($"{read.Item.Url}: {read.Page.Error}");
            }
        }
    }

    private sealed record ResearchPageRead(BingSearchResult Item, WebPageReadResult Page);

    private sealed record WikipediaEvidence(BingSearchResult Item, ResearchPage Page);
}

internal sealed record ResearchEvidence(IReadOnlyList<BingSearchResult> Items, IReadOnlyList<ResearchPage> Pages, IReadOnlyList<string> PageErrors, string? Error)
{
    public static ResearchEvidence Failure(string error) => new([], [], [], error);
}

internal sealed record ResearchPage(BingSearchResult SearchItem, WebPageReadResult Page);
