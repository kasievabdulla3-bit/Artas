using System.Text.Json;
using System.Text.Json.Nodes;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Applications;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class ApplicationCatalogTests : IDisposable
{
    private readonly string _rootPath = Path.Combine(Path.GetTempPath(), "artas-app-index-" + Guid.NewGuid().ToString("N"));
    private readonly string _desktopPath;
    private readonly string _indexPath;
    private readonly FakeDesktopLauncher _launcher = new();

    public ApplicationCatalogTests()
    {
        _desktopPath = Path.Combine(_rootPath, "desktop");
        _indexPath = Path.Combine(_rootPath, "index", "apps.json");
        Directory.CreateDirectory(_desktopPath);
    }

    [Fact]
    public void SteamVdfValueParsesQuotedValues()
    {
        Assert.Equal("D:\\SteamLibrary", ApplicationCatalog.VdfValue("    \"path\"    \"D:\\SteamLibrary\"", "path"));
        Assert.Equal("Test Game", ApplicationCatalog.VdfValue("    \"name\"    \"Test Game\"", "name"));
        Assert.Null(ApplicationCatalog.VdfValue("    \"other\"    \"x\"", "name"));
    }

    [Fact]
    public async Task EpicManifestUsesDisplayNameAndBoundedInstallExecutable()
    {
        var gameRoot = Path.Combine(_rootPath, "epic-game");
        Directory.CreateDirectory(gameRoot);
        var executable = Path.Combine(gameRoot, "game.exe");
        await File.WriteAllTextAsync(executable, "test");
        var manifest = Path.Combine(_rootPath, "game.item");
        await File.WriteAllTextAsync(manifest, JsonSerializer.Serialize(new
        {
            DisplayName = "Epic Test Game",
            InstallLocation = gameRoot,
            LaunchExecutable = "game.exe",
            AppName = "EpicTestApp",
            CatalogNamespace = "namespace-one",
            CatalogItemId = "item-one",
        }));

        Assert.True(ApplicationCatalog.TryReadEpicManifest(manifest, out var name, out var target));
        Assert.True(ApplicationCatalog.TryReadEpicManifestDetails(manifest, out _, out _, out var launchUri));
        Assert.Equal("com.epicgames.launcher://apps/namespace-one%3Aitem-one%3AEpicTestApp?action=launch&silent=true", launchUri);
        Assert.Equal("Epic Test Game", name);
        Assert.Equal(executable, target);

        await File.WriteAllTextAsync(manifest, JsonSerializer.Serialize(new
        {
            DisplayName = "Epic Test Game",
            InstallLocation = gameRoot,
            LaunchExecutable = "../escape.exe",
        }));
        Assert.False(ApplicationCatalog.TryReadEpicManifest(manifest, out _, out _));
    }

    [Fact]
    public void StoreApplicationUsesExplorerLauncherInsteadOfTreatingAppIdAsExecutable()
    {
        var explorer = CreateExecutable("explorer.exe");
        var entry = new InstalledApplication("Store Game", "Publisher.Game_abc!App", "windows-store", "app", ["shell:AppsFolder\\Publisher.Game_abc!App"], explorer);

        var created = ApplicationCatalog.TryCreateLaunchPlan(entry, out var plan, out var error);

        Assert.True(created, error);
        Assert.Equal(explorer, plan.ExecutablePath);
        Assert.Equal("shell:AppsFolder\\Publisher.Game_abc!App", Assert.Single(plan.Arguments));
        Assert.True(plan.TrustedArguments);
        Assert.False(plan.UntrustedDefinition);
    }

    [Fact]
    public async Task ShellLikeApplicationRequiresApprovalOnlyForAutonomousPlan()
    {
        _launcher.Resolution = name => name == "bash" ? "/bin/bash" : null;
        var dispatcher = Dispatcher(Catalog());
        var request = Request("bash") with { Origin = ToolExecutionOrigin.AutonomousPlan };
        var direct = await dispatcher.ExecuteAsync(Request("bash"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, direct.Status);

        var first = await dispatcher.ExecuteAsync(request, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, first.Status);
        Assert.Contains("indirect command execution", first.Message, StringComparison.OrdinalIgnoreCase);
        var approved = await dispatcher.ExecuteAsync(request with { Approval = new ToolApproval("launch_app", first.ApprovalFingerprint!) }, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.Equal("/bin/bash", _launcher.LaunchedPath);
    }

    private ApplicationCatalog Catalog() => new(_indexPath, new JsonObject { ["game_dirs"] = new JsonArray() });

    private ToolDispatcher Dispatcher(ApplicationCatalog catalog) => new([new LaunchAppToolAction(_launcher, catalog)]);

    private static ToolExecutionRequest Request(string name) =>
        new(new FastIntent("launch_app", new Dictionary<string, object?> { ["name"] = name }, .95), null, null);

    private string CreateExecutable(string name)
    {
        var path = Path.Combine(_rootPath, name);
        File.WriteAllText(path, "#!/bin/sh\nexit 0\n");
        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_rootPath, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class FakeDesktopLauncher : IDesktopLauncher
    {
        public Func<string, string?> Resolution { get; set; } = _ => null;

        public bool CanOpenUrls => true;

        public bool CanOpenPaths => true;

        public string? LaunchedPath { get; private set; }

        public IReadOnlyList<string>? LaunchedArguments { get; private set; }

        public string? ResolveApplication(string name) => Resolution(name);

        public void OpenUrl(Uri uri)
        {
        }

        public void OpenPath(string path)
        {
        }

        public void ResetLaunch()
        {
            LaunchedPath = null;
            LaunchedArguments = null;
        }

        public void LaunchApplication(string executablePath) => LaunchedPath = executablePath;

        public void LaunchApplication(string executablePath, IReadOnlyList<string> arguments, string? workingDirectory)
        {
            LaunchedPath = executablePath;
            LaunchedArguments = arguments;
        }
    }
    [Fact]
    public void RussianGameAliasesExpandToInstalledNames()
    {
        Assert.Contains("counterstrike2", ApplicationCatalog.QueryCandidates("кс"));
        Assert.Contains("dota2", ApplicationCatalog.QueryCandidates("дота"));
        Assert.Contains("dota2", ApplicationCatalog.QueryCandidates("доту"));
        Assert.Contains("minecraft", ApplicationCatalog.QueryCandidates("майнкрафт"));
        Assert.Contains("terraria", ApplicationCatalog.QueryCandidates("террарию"));
    }

    [Fact]
    public void RussianAccusativeGameNameResolvesIndexedLatinApplication()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_indexPath)!);
        File.WriteAllText(_indexPath, """
            [{"name":"Terraria","target":"C:/Games/Terraria/Terraria.exe","source":"steam-library","kind":"game"}]
            """);
        var catalog = Catalog();

        var resolution = catalog.Resolve("террарию", _launcher);

        Assert.Equal("Terraria", resolution.Entry?.Name);
    }

}
