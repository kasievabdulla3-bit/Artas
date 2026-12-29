using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class DesktopToolTests
{
    private readonly FakeDesktopLauncher _launcher = new();
    private readonly ToolDispatcher _dispatcher;

    public DesktopToolTests()
    {
        _dispatcher = new ToolDispatcher([new OpenUrlToolAction(_launcher), new SearchWebToolAction(_launcher), new LaunchAppToolAction(_launcher)]);
    }

    [Fact]
    public async Task OpenUrlNormalizesHttpsAndUsesDesktopLauncher()
    {
        var result = await ExecuteAsync("open_url", Args("url", "example.com/docs"));

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal("https://example.com/docs", _launcher.OpenedUrl?.AbsoluteUri);
    }


    [Fact]
    public async Task OpenUrlRequiresExactApprovalForPrivateNetworkTargets()
    {
        var request = new ToolExecutionRequest(new FastIntent("open_url", Args("url", "http://127.0.0.1:8080/admin"), .95), null, null, ToolExecutionOrigin.AutonomousPlan);
        var first = await _dispatcher.ExecuteAsync(request, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, first.Status);
        Assert.Null(_launcher.OpenedUrl);

        var approved = await _dispatcher.ExecuteAsync(request with { Approval = new ToolApproval("open_url", first.ApprovalFingerprint!) }, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.Equal("http://127.0.0.1:8080/admin", _launcher.OpenedUrl?.AbsoluteUri);
    }

    [Fact]
    public async Task PrivateNetworkApprovalDoesNotTransferToDifferentUrl()
    {
        var original = new ToolExecutionRequest(new FastIntent("open_url", Args("url", "http://localhost:8080/one"), .95), null, null, ToolExecutionOrigin.AutonomousPlan);
        var first = await _dispatcher.ExecuteAsync(original, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, first.Status);

        var changed = new ToolExecutionRequest(new FastIntent("open_url", Args("url", "http://localhost:8080/two"), .95), null, new ToolApproval("open_url", first.ApprovalFingerprint!), ToolExecutionOrigin.AutonomousPlan);
        var second = await _dispatcher.ExecuteAsync(changed, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, second.Status);
        Assert.Null(_launcher.OpenedUrl);
    }

    [Fact]
    public async Task OpenUrlBlocksSecretLookingQueryMaterial()
    {
        var result = await ExecuteAsync("open_url", Args("url", "https://example.com/?token=sk-1111111111aaaaaaaaaaaaaaaa"));

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Null(_launcher.OpenedUrl);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///etc/passwd")]
    [InlineData("https://user:password@example.com")]
    public async Task OpenUrlRejectsUnsafeSchemesAndCredentials(string url)
    {
        var result = await ExecuteAsync("open_url", Args("url", url));

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Null(_launcher.OpenedUrl);
    }


    [Fact]
    public async Task SearchWebBuildsBoundedBingUrlWithoutShell()
    {
        var result = await ExecuteAsync("search_web", Args("query", "artas local ai"));

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal("https://www.bing.com/search?q=artas%20local%20ai", _launcher.OpenedUrl?.AbsoluteUri);
    }

    [Fact]
    public async Task SearchWebBlocksSecretLookingQueries()
    {
        var result = await ExecuteAsync("search_web", Args("query", "sk-1111111111aaaaaaaaaaaaaaaa"));

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Null(_launcher.OpenedUrl);
    }

    [Fact]
    public async Task LaunchAppUsesResolvedExecutableWithoutArguments()
    {
        var result = await ExecuteAsync("launch_app", Args("name", "steam"));

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal("/usr/bin/steam", _launcher.LaunchedPath);
    }

    [Fact]
    public async Task LaunchAppAllowsExplicitExecutablePathForDirectUser()
    {
        var executable = Path.Combine(Path.GetTempPath(), "artas-direct-launch-" + Guid.NewGuid().ToString("N") + ".exe");
        await File.WriteAllTextAsync(executable, "probe");
        try
        {
            var result = await ExecuteAsync("launch_app", Args("name", executable));

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.Equal(executable, _launcher.LaunchedPath);
        }
        finally
        {
            File.Delete(executable);
        }
    }

    [Fact]
    public async Task LaunchAppRejectsPathsAndMissingApplications()
    {
        var pathResult = await ExecuteAsync("launch_app", Args("name", "../steam"));
        var missingResult = await ExecuteAsync("launch_app", Args("name", "missing"));

        Assert.Equal(ToolExecutionStatus.Blocked, pathResult.Status);
        Assert.Equal(ToolExecutionStatus.Blocked, missingResult.Status);
        Assert.Null(missingResult.UserFacingDetail);
        Assert.Null(_launcher.LaunchedPath);
    }

    private Task<ToolExecutionResult> ExecuteAsync(string tool, IReadOnlyDictionary<string, object?> arguments) =>
        _dispatcher.ExecuteAsync(new ToolExecutionRequest(new FastIntent(tool, arguments, .95), null, null), CancellationToken.None);

    private static Dictionary<string, object?> Args(params object?[] values)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        for (var i = 0; i < values.Length; i += 2)
        {
            result[(string)values[i]!] = values[i + 1];
        }

        return result;
    }

    private sealed class FakeDesktopLauncher : IDesktopLauncher
    {
        public bool CanOpenUrls => true;

        public bool CanOpenPaths => true;

        public Uri? OpenedUrl { get; private set; }

        public string? LaunchedPath { get; private set; }

        public IReadOnlyList<string>? LaunchedArguments { get; private set; }

        public string? LaunchedWorkingDirectory { get; private set; }

        public string? OpenedPath { get; private set; }

        public string? ResolveApplication(string name) => name == "steam" ? "/usr/bin/steam" : null;

        public void OpenUrl(Uri uri) => OpenedUrl = uri;

        public void OpenPath(string path) => OpenedPath = path;

        public void LaunchApplication(string executablePath) => LaunchedPath = executablePath;

        public void LaunchApplication(string executablePath, IReadOnlyList<string> arguments, string? workingDirectory)
        {
            LaunchedPath = executablePath;
            LaunchedArguments = arguments;
            LaunchedWorkingDirectory = workingDirectory;
        }
    }
}
