using System.Net;
using System.Net.Sockets;
using System.Text;
using Artas.Core.Privacy;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class FetchWebpageToolTests
{
    private readonly ToolDispatcher _dispatcher = new([
        new FetchWebpageToolAction(new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true))),
    ]);

    [Fact]
    public async Task LocalWebpageRequiresApprovalThenExtractsVisibleTextAndLinks()
    {
        using var server = TestHttpServer.Start("""
            HTTP/1.1 200 OK
            Content-Type: text/html; charset=utf-8
            Connection: close

            <html><head><title>Test &amp; Title</title><style>.x{}</style><script>hiddenScript()</script></head><body><h1>Hello</h1><p>visible&nbsp;text</p><a href="/next">Next page</a></body></html>
            """);
        var port = server.Port;
        var request = Request($"http://127.0.0.1:{port}/page");
        var first = await _dispatcher.ExecuteAsync(request, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, first.Status);

        var result = await _dispatcher.ExecuteAsync(request with { Approval = new ToolApproval("fetch_webpage", first.ApprovalFingerprint!) }, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Contains("Title: Test & Title", result.UserFacingDetail);
        Assert.Contains("visible text", result.UserFacingDetail);
        Assert.Contains($"http://127.0.0.1:{port}/next", result.UserFacingDetail);
        Assert.DoesNotContain("hiddenScript", result.UserFacingDetail);
        Assert.Contains("Untrusted web content", result.UserFacingDetail);
    }

    [Fact]
    public async Task CompressedResponseIsRejectedFailClosed()
    {
        using var server = TestHttpServer.Start("""
            HTTP/1.1 200 OK
            Content-Type: text/html; charset=utf-8
            Content-Encoding: gzip
            Connection: close

            not-really-gzip
            """);
        var request = Request($"http://127.0.0.1:{server.Port}/");
        var first = await _dispatcher.ExecuteAsync(request, CancellationToken.None);
        var result = await _dispatcher.ExecuteAsync(request with { Approval = new ToolApproval("fetch_webpage", first.ApprovalFingerprint!) }, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Failed, result.Status);
        Assert.Contains("Compressed", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ApprovedPrivateOriginCannotRedirectToDifferentHost()
    {
        using var server = TestHttpServer.Start("""
            HTTP/1.1 302 Found
            Location: http://localhost:1/
            Connection: close


            """);
        var request = Request($"http://127.0.0.1:{server.Port}/");
        var first = await _dispatcher.ExecuteAsync(request, CancellationToken.None);
        var result = await _dispatcher.ExecuteAsync(request with { Approval = new ToolApproval("fetch_webpage", first.ApprovalFingerprint!) }, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Failed, result.Status);
        Assert.Contains("different host", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static ToolExecutionRequest Request(string url) =>
        new(new FastIntent("fetch_webpage", new Dictionary<string, object?> { ["url"] = url, ["max_chars"] = 12000 }, .95), null, null);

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
