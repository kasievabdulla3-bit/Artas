using System.Net;
using System.Net.Http.Headers;

namespace Artas.Execution.Network;

internal static class BoundedWebFetcher
{
    public const int MaxBytes = 1024 * 1024;
    private const int MaxRedirects = 3;
    private static readonly TimeSpan TotalBudget = TimeSpan.FromSeconds(8);
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.None,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(4),
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    public static Task<WebResourceFetchResult> FetchAsync(Uri startUri, bool approvedPrivateOrigin, CancellationToken cancellationToken, DateTime? deadlineUtc = null) =>
        FetchAsync(startUri, approvedPrivateOrigin, MaxBytes, cancellationToken, deadlineUtc);

    public static async Task<WebResourceFetchResult> FetchAsync(Uri startUri, bool approvedPrivateOrigin, int maxBytes, CancellationToken cancellationToken, DateTime? deadlineUtc = null)
    {
        var current = startUri;
        var redirects = 0;
        var deadline = deadlineUtc ?? DateTime.UtcNow + TotalBudget;
        if (deadline - DateTime.UtcNow > TotalBudget)
        {
            deadline = DateTime.UtcNow + TotalBudget;
        }
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                return WebResourceFetchResult.Failure("The total bounded webpage reading time budget was exceeded.");
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(remaining);
            var requestUri = new UriBuilder(current) { Fragment = string.Empty }.Uri;
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
            request.Headers.UserAgent.ParseAdd("Artas/1.0");
            request.Headers.UserAgent.ParseAdd("(local-first-operator)");
            request.Headers.Accept.ParseAdd("text/html");
            request.Headers.Accept.ParseAdd("text/plain");
            request.Headers.Accept.ParseAdd("application/xhtml+xml");
            request.Headers.Accept.ParseAdd("application/xml");
            request.Headers.Accept.ParseAdd("application/json;q=0.8");
            request.Headers.AcceptEncoding.ParseAdd("identity");

            HttpResponseMessage response;
            try
            {
                response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return WebResourceFetchResult.Failure("The total bounded webpage reading time budget was exceeded.");
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or System.Net.Sockets.SocketException)
            {
                return WebResourceFetchResult.Failure("Webpage request failed: " + ex.Message);
            }

            using (response)
            {
                if (IsRedirect(response.StatusCode))
                {
                    redirects++;
                    if (redirects > MaxRedirects)
                    {
                        return WebResourceFetchResult.Failure("The webpage exceeded the safe redirect limit.");
                    }

                    var location = response.Headers.Location;
                    if (location is null)
                    {
                        return WebResourceFetchResult.Failure("The webpage redirect did not contain a Location target.");
                    }

                    if (!WebUrlSecurity.TryNormalize(new Uri(current, location).AbsoluteUri, out var redirect, out var normalizeError))
                    {
                        return WebResourceFetchResult.Failure("Redirect rejected: " + normalizeError);
                    }

                    var redirectClass = await WebUrlSecurity.ClassifyAsync(redirect!, cancellationToken).ConfigureAwait(false);
                    var sameHost = string.Equals(current.Host, redirect!.Host, StringComparison.OrdinalIgnoreCase);
                    if (approvedPrivateOrigin)
                    {
                        if (!sameHost)
                        {
                            return WebResourceFetchResult.Failure("The approved local/private origin attempted to redirect to a different host.");
                        }
                    }
                    else if (redirectClass != WebNetworkClass.Public)
                    {
                        return WebResourceFetchResult.Failure("The webpage redirected to a local/private or DNS-unverified target that was not explicitly approved.");
                    }

                    current = redirect!;
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    return WebResourceFetchResult.Failure($"Webpage request returned HTTP {(int)response.StatusCode}.");
                }

                if (response.Content.Headers.ContentLength > maxBytes)
                {
                    return WebResourceFetchResult.Failure("The webpage exceeds the bounded reading limit.");
                }

                if (response.Content.Headers.ContentEncoding.Any(value => !string.Equals(value, "identity", StringComparison.OrdinalIgnoreCase)))
                {
                    return WebResourceFetchResult.Failure("Compressed webpage responses are rejected by the bounded safe reader.");
                }

                var contentType = response.Content.Headers.ContentType;
                var raw = await ReadBoundedAsync(response, deadline, maxBytes, timeout.Token).ConfigureAwait(false);
                if (raw is null)
                {
                    return WebResourceFetchResult.Failure("The webpage exceeded the safe byte/time reading budget.");
                }

                return new WebResourceFetchResult(raw, contentType, current, null);
            }
        }
    }

    private static bool IsRedirect(HttpStatusCode status) => status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static async Task<byte[]?> ReadBoundedAsync(HttpResponseMessage response, DateTime deadline, int maxBytes, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream(Math.Min(maxBytes, 128 * 1024));
        var buffer = new byte[65536];
        var total = 0;
        while (total <= maxBytes)
        {
            if (DateTime.UtcNow >= deadline)
            {
                return null;
            }

            var read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, maxBytes + 1 - total)), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            output.Write(buffer, 0, read);
        }

        return total > maxBytes ? null : output.ToArray();
    }
}

internal sealed record WebResourceFetchResult(byte[]? Body, MediaTypeHeaderValue? ContentType, Uri? FinalUri, string? Error)
{
    public static WebResourceFetchResult Failure(string error) => new(null, null, null, error);
}
