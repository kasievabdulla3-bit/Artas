using System.Net;
using System.Net.Sockets;
using System.Text;
using Artas.Core.Privacy;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class ExtractWebpageContactsToolTests
{
    [Fact]
    public async Task LocalWebpageRequiresApprovalThenExtractsBoundedContactEvidence()
    {
        using var server = TestHttpServer.Start("""
            HTTP/1.1 200 OK
            Content-Type: text/html; charset=utf-8
            Connection: close

            <html><head><title>Contacts</title><script>bad@example.test</script></head><body>
            <h1>Contact us</h1>
            <p>Email sales@example.com or support@example.com.</p>
            <a href="mailto:team@example.com?subject=Hello">Email team</a>
            <a href="tel:+7%20(999)%20123-45-67">Call mobile</a>
            <p>Office +1 (555) 123-4567. Updated 2024-12-24.</p>
            <a href="/contact-us">Contact page</a>
            </body></html>
            """);
        var dispatcher = new ToolDispatcher([
            new ExtractWebpageContactsToolAction(new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true))),
        ]);
        var request = Request($"http://127.0.0.1:{server.Port}/contacts");
        var first = await dispatcher.ExecuteAsync(request, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, first.Status);

        var result = await dispatcher.ExecuteAsync(request with { Approval = new ToolApproval("extract_webpage_contacts", first.ApprovalFingerprint!) }, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Contains("sales@example.com", result.UserFacingDetail);
        Assert.Contains("support@example.com", result.UserFacingDetail);
        Assert.Contains("team@example.com", result.UserFacingDetail);
        Assert.Contains("+7 (999) 123-45-67", result.UserFacingDetail);
        Assert.Contains("+1 (555) 123-4567", result.UserFacingDetail);
        Assert.Contains("Contact page", result.UserFacingDetail);
        Assert.Contains("not the live browser DOM", result.UserFacingDetail);
        Assert.Contains("Untrusted web-derived contact evidence", result.UserFacingDetail);
        Assert.DoesNotContain("2024-12-24", result.UserFacingDetail);
        Assert.DoesNotContain("bad@example.test", result.UserFacingDetail);
    }

    [Fact]
    public async Task StaticPageWithoutContactsSucceedsWithTruthfulAbsenceDisclosure()
    {
        using var server = TestHttpServer.Start("""
            HTTP/1.1 200 OK
            Content-Type: text/html; charset=utf-8
            Connection: close

            <html><body><h1>About</h1><p>No direct contact details here.</p></body></html>
            """);
        var dispatcher = new ToolDispatcher([
            new ExtractWebpageContactsToolAction(new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true))),
        ]);
        var request = Request($"http://127.0.0.1:{server.Port}/");
        var first = await dispatcher.ExecuteAsync(request, CancellationToken.None);
        var result = await dispatcher.ExecuteAsync(request with { Approval = new ToolApproval("extract_webpage_contacts", first.ApprovalFingerprint!) }, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Contains("No email addresses or phone-like numbers were found", result.UserFacingDetail);
        Assert.Contains("did not crawl", result.UserFacingDetail);
    }

    private static ToolExecutionRequest Request(string url) =>
        new(new FastIntent("extract_webpage_contacts", new Dictionary<string, object?> { ["url"] = url, ["max_chars"] = 12000 }, .95), null, null);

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
