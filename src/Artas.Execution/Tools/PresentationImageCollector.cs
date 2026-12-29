using System.Text;
using System.Text.Json;
using Artas.Core.Privacy;
using Artas.Execution.Network;

namespace Artas.Execution.Tools;

internal static class PresentationImageCollector
{
    private const int DesiredCount = 5;
    private static readonly TimeSpan TotalBudget = TimeSpan.FromSeconds(16);

    internal static async Task<PresentationImageCollection> CollectSlidesAsync(string topic, string[] titles, PrivacyGateway gateway, PresentationSources? sources, IReadOnlyList<string>? supplied, CancellationToken token)
    {
        var options = sources?.Choices ?? new MediaChoices();
        var slots = Math.Min(DesiredCount,titles.Length);
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(token);
        timer.CancelAfter(TotalBudget);
        var results = new List<PresentationImageData>();
        var errors = new List<string>();
        var deadline = DateTime.UtcNow + TotalBudget;
        for (var i=0; i<slots && !timer.IsCancellationRequested; i++)
        {
            var index = i*titles.Length/slots;
            var query = i == 0 ? topic : topic + " " + titles[index];
            try
            {
                IReadOnlyList<(string ImageUrl, string SourceUrl)> matches = [];
                if (supplied is not null && i < supplied.Count) matches = [(supplied[i],supplied[i])];
                if (matches.Count == 0 && sources is not null && options.Pinterest)
                {
                    try { matches = await sources.FindPinsAsync(query,options.Partner,gateway,timer.Token); }
                    catch (Exception error) when (error is JsonException or IOException or HttpRequestException or InvalidOperationException or TaskCanceledException)
                    { errors.Add("Pinterest недоступен."); }
                }
                if (matches.Count == 0 && options.Openverse)
                {
                    try { matches = await FindOpenverseCandidatesAsync(query,gateway,errors,deadline,timer.Token); }
                    catch (Exception error) when (error is JsonException or IOException or HttpRequestException or InvalidOperationException or KeyNotFoundException)
                    { errors.Add("Openverse недоступен."); }
                }
                if (matches.Count == 0 && options.Wikimedia)
                    matches = await FindWikipediaCandidatesAsync(i == 0 ? topic : titles[index],gateway,errors,deadline,timer.Token);
                foreach (var candidate in matches.Take(3))
                {
                    if (results.Any(x => x.SourceUrl == candidate.SourceUrl)) continue;
                    var picture = await DownloadAsync(candidate.ImageUrl,candidate.SourceUrl,gateway,deadline,timer.Token);
                    if (picture is null || results.Sum(x=>x.Bytes.Length)+picture.Bytes.Length > 16*1024*1024
                        || results.Any(x=>x.Bytes.AsSpan().SequenceEqual(picture.Bytes))) continue;
                    results.Add(picture with { SlideIndex = index });
                    break;
                }
            }
            catch (Exception e) when (!token.IsCancellationRequested && e is HttpRequestException or IOException or JsonException or OperationCanceledException or TimeoutException or InvalidOperationException or ArgumentException)
            {
                errors.Add("Источник иллюстраций временно недоступен.");
            }
        }
        token.ThrowIfCancellationRequested();
        return new PresentationImageCollection(results,errors);
    }

    private static async Task<IReadOnlyList<(string ImageUrl, string SourceUrl)>> FindOpenverseCandidatesAsync(string topic, PrivacyGateway privacyGateway, List<string> errors, DateTime deadline, CancellationToken cancellationToken)
    {
        var endpoint = new Uri("https://api.openverse.org/v1/images/?q=" + Uri.EscapeDataString(topic) + "&page_size=6");
        if (await WebUrlSecurity.ClassifyAsync(endpoint, cancellationToken).ConfigureAwait(false) != WebNetworkClass.Public)
        {
            errors.Add("Openverse endpoint was not DNS-verified as public.");
            return [];
        }

        privacyGateway.RecordExternalTransmission(topic, "openverse-image-search", "presentation_images", "one bounded public GET without cookies/POST");
        var resource = await BoundedWebFetcher.FetchAsync(endpoint, approvedPrivateOrigin: false, cancellationToken, deadline).ConfigureAwait(false);
        if (resource.Body is null)
        {
            errors.Add("Openverse image search failed: " + resource.Error);
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(resource.Body);
            return document.RootElement.GetProperty("results").EnumerateArray()
                .Select(item => (
                    ImageUrl: item.TryGetProperty("url", out var url) ? url.GetString() : null,
                    SourceUrl: item.TryGetProperty("foreign_landing_url", out var source) ? source.GetString() : null))
                .Where(item => !string.IsNullOrWhiteSpace(item.ImageUrl))
                .Select(item => (item.ImageUrl!, string.IsNullOrWhiteSpace(item.SourceUrl) ? endpoint.AbsoluteUri : item.SourceUrl!))
                .ToArray();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            errors.Add("Openverse response format changed or was incomplete.");
            return [];
        }
    }

    private static async Task<IReadOnlyList<(string ImageUrl, string SourceUrl)>> FindWikipediaCandidatesAsync(string topic, PrivacyGateway privacyGateway, List<string> errors, DateTime deadline, CancellationToken cancellationToken)
    {
        try
        {
            var searchEndpoint = new Uri("https://ru.wikipedia.org/w/api.php?action=opensearch&limit=1&namespace=0&format=json&search=" + Uri.EscapeDataString(topic));
            privacyGateway.RecordExternalTransmission(topic, "ru.wikipedia.org", "wikipedia_image_topic_lookup", "bounded public GET without cookies/POST");
            var searchResource = await BoundedWebFetcher.FetchAsync(searchEndpoint, approvedPrivateOrigin: false, 128 * 1024, cancellationToken, deadline).ConfigureAwait(false);
            if (searchResource.Body is null)
            {
                return [];
            }

            using var searchDocument = JsonDocument.Parse(searchResource.Body);
            var root = searchDocument.RootElement;
            if (root.GetArrayLength() < 4 || root[1].GetArrayLength() == 0 || root[3].GetArrayLength() == 0)
            {
                return [];
            }

            var articleTitle = root[1][0].GetString();
            var articleUrl = root[3][0].GetString();
            if (string.IsNullOrWhiteSpace(articleTitle) || string.IsNullOrWhiteSpace(articleUrl))
            {
                return [];
            }

            var summaryEndpoint = new Uri("https://ru.wikipedia.org/api/rest_v1/page/summary/" + Uri.EscapeDataString(articleTitle.Replace(' ', '_')));
            privacyGateway.RecordExternalTransmission(articleTitle, "ru.wikipedia.org", "wikipedia_image_summary", "bounded public GET without cookies/POST");
            var summaryResource = await BoundedWebFetcher.FetchAsync(summaryEndpoint, approvedPrivateOrigin: false, 256 * 1024, cancellationToken, deadline).ConfigureAwait(false);
            if (summaryResource.Body is null)
            {
                return [];
            }

            using var summaryDocument = JsonDocument.Parse(summaryResource.Body);
            var candidates = new List<string>();
            if (summaryDocument.RootElement.TryGetProperty("originalimage", out var original)
                && original.TryGetProperty("source", out var originalSource)
                && originalSource.GetString() is { Length: > 0 } originalUrl)
            {
                candidates.Add(originalUrl);
            }

            if (summaryDocument.RootElement.TryGetProperty("thumbnail", out var thumbnail)
                && thumbnail.TryGetProperty("source", out var thumbnailSource)
                && thumbnailSource.GetString() is { Length: > 0 } thumbnailUrl)
            {
                candidates.Add(thumbnailUrl);
            }

            var mediaEndpoint = new Uri("https://ru.wikipedia.org/api/rest_v1/page/media-list/" + Uri.EscapeDataString(articleTitle.Replace(' ', '_')));
            privacyGateway.RecordExternalTransmission(articleTitle, "ru.wikipedia.org", "wikipedia_article_media_list", "bounded public GET without cookies/POST");
            var mediaResource = await BoundedWebFetcher.FetchAsync(mediaEndpoint, approvedPrivateOrigin: false, 512 * 1024, cancellationToken, deadline).ConfigureAwait(false);
            if (mediaResource.Body is not null)
            {
                using var mediaDocument = JsonDocument.Parse(mediaResource.Body);
                if (mediaDocument.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in items.EnumerateArray().Take(24))
                    {
                        if (!item.TryGetProperty("type", out var type) || type.GetString() != "image" || !item.TryGetProperty("srcset", out var srcset) || srcset.ValueKind != JsonValueKind.Array)
                        {
                            continue;
                        }

                        var selected = srcset.EnumerateArray()
                            .Select(source => source.TryGetProperty("src", out var src) ? src.GetString() : null)
                            .Where(src => !string.IsNullOrWhiteSpace(src))
                            .LastOrDefault();
                        if (selected is not null)
                        {
                            candidates.Add(selected.StartsWith("//", StringComparison.Ordinal) ? "https:" + selected : selected);
                        }
                    }
                }
            }

            return candidates
                .Where(url => url.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || url.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) || url.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || url.Contains("/thumb/", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(5)
                .Select(url => (url, articleUrl))
                .ToArray();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or HttpRequestException or IOException or ArgumentException or OperationCanceledException)
        {
            errors.Add("Wikipedia image lookup was unavailable.");
            return [];
        }
    }

    private static async Task<PresentationImageData?> DownloadAsync(string imageUrl, string sourceUrl, PrivacyGateway privacyGateway, DateTime deadline, CancellationToken cancellationToken)
    {
        if (!WebUrlSecurity.TryNormalize(imageUrl, out var uri, out _) || uri is null)
        {
            return null;
        }

        if (await WebUrlSecurity.ClassifyAsync(uri, cancellationToken).ConfigureAwait(false) != WebNetworkClass.Public)
        {
            return null;
        }

        privacyGateway.RecordExternalTransmission(uri.AbsoluteUri, uri.Host, "presentation_image_download", "one bounded public image GET without cookies/POST; no user content");
        var resource = await BoundedWebFetcher.FetchAsync(uri, approvedPrivateOrigin: false, 4 * 1024 * 1024, cancellationToken, deadline).ConfigureAwait(false);
        var bytes = resource.Body;
        if (bytes is null || bytes.Length < 1024)
        {
            return null;
        }

        string? extension = null;
        if (bytes.Length > 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
        {
            extension = ".png";
        }
        else if (bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8)
        {
            extension = ".jpg";
        }

        if (extension is null || !TryGetImageDimensions(bytes, extension, out var width, out var height) || width < 180 || height < 140 || (long)width * height > 40000000)
        {
            return null;
        }

        return new PresentationImageData(bytes, extension, sourceUrl, width, height);
    }

    internal static bool TryGetImageDimensions(byte[] bytes, string extension, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (extension.Equals(".png", StringComparison.OrdinalIgnoreCase))
        {
            if (bytes.Length < 24)
            {
                return false;
            }

            width = ReadBigEndianInt(bytes, 16);
            height = ReadBigEndianInt(bytes, 20);
            return width > 0 && height > 0;
        }

        if (bytes.Length < 4 || bytes[0] != 0xFF || bytes[1] != 0xD8)
        {
            return false;
        }

        var position = 2;
        while (position + 9 < bytes.Length)
        {
            if (bytes[position] != 0xFF)
            {
                position++;
                continue;
            }

            var marker = bytes[position + 1];
            position += 2;
            if (marker is 0xD8 or 0x01 || marker is >= 0xD0 and <= 0xD7)
            {
                continue;
            }

            if (position + 2 > bytes.Length)
            {
                return false;
            }

            var length = (bytes[position] << 8) | bytes[position + 1];
            if (length < 2 || position + length > bytes.Length)
            {
                return false;
            }

            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                height = (bytes[position + 3] << 8) | bytes[position + 4];
                width = (bytes[position + 5] << 8) | bytes[position + 6];
                return width > 0 && height > 0;
            }

            position += length;
        }

        return false;
    }

    private static int ReadBigEndianInt(byte[] bytes, int offset) =>
        (bytes[offset] << 24) | (bytes[offset + 1] << 16) | (bytes[offset + 2] << 8) | bytes[offset + 3];
}

internal sealed record PresentationImageCollection(IReadOnlyList<PresentationImageData> Images, IReadOnlyList<string> Errors);
