using System.Net;
using System.Net.Sockets;
using System.Text;
using Artas.Core.Privacy;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class SearchWebpageTextToolTests
{
    [Fact]
    public async Task LocalWebpageRequiresApprovalThenFindsExactStaticTextEvidence()
    {
        using var server = TestHttpServer.Start("""
            HTTP/1.1 200 OK
            Content-Type: text/html; charset=utf-8
            Connection: close

            <html><head><title>Prices</title><script>secret price 999</script></head><body>
            <h1>Products</h1>
            <p>The current price is 42 EUR for the basic plan.</p>
            <p>Other text.</p>
            </body></html>
            """);
        var dispatcher = new ToolDispatcher([
            new SearchWebpageTextToolAction(new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true))),
        ]);
        var request = Request($"http://127.0.0.1:{server.Port}/pricing", "price is 42 EUR");
        var first = await dispatcher.ExecuteAsync(request, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, first.Status);

        var result = await dispatcher.ExecuteAsync(request with { Approval = new ToolApproval("search_webpage_text", first.ApprovalFingerprint!) }, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Contains("Matches: 1", result.UserFacingDetail);
        Assert.Contains("price is 42 EUR", result.UserFacingDetail);
        Assert.Contains("not the live browser DOM", result.UserFacingDetail);
        Assert.Contains("Untrusted web-derived evidence", result.UserFacingDetail);
        Assert.DoesNotContain("secret price 999", result.UserFacingDetail);
    }

    [Fact]
    public async Task MissingStaticTextIsTruthfulAbsenceRatherThanLiveDomClaim()
    {
        using var server = TestHttpServer.Start("""
            HTTP/1.1 200 OK
            Content-Type: text/html; charset=utf-8
            Connection: close

            <html><body><h1>About</h1><p>Static visible text.</p></body></html>
            """);
        var dispatcher = new ToolDispatcher([
            new SearchWebpageTextToolAction(new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true))),
        ]);
        var request = Request($"http://127.0.0.1:{server.Port}/", "rendered price");
        var first = await dispatcher.ExecuteAsync(request, CancellationToken.None);
        var result = await dispatcher.ExecuteAsync(request with { Approval = new ToolApproval("search_webpage_text", first.ApprovalFingerprint!) }, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Contains("Exact query text was not found", result.UserFacingDetail);
        Assert.Contains("rendered by JavaScript", result.UserFacingDetail);
        Assert.Contains("did not crawl", result.UserFacingDetail);
    }

    private static ToolExecutionRequest Request(string url, string query) =>
        new(new FastIntent("search_webpage_text", new Dictionary<string, object?> { ["url"] = url, ["query"] = query, ["max_chars"] = 12000 }, .95), null, null);

    private sealed class TestHttpServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _serve;

        private TestHttpServer(TcpListener listener, string response)
        {
            _listener = listener;
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _serve = Task.Run(async () =>
            {
                using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                var buffer = new byte[8192];
                using var stream = client.GetStream();
                _ = await stream.ReadAsync(buffer, _stop.Token);
                var bytes = Encoding.ASCII.GetBytes(response.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal));
                await stream.WriteAsync(bytes, _stop.Token);
            });
        }

        public int Port { get; }

        public static TestHttpServer Start(string response)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return new TestHttpServer(listener, response);
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            try
            {
                _serve.Wait(TimeSpan.FromMilliseconds(300));
            }
            catch (AggregateException)
            {
            }

            _stop.Dispose();
        }
    }
}
