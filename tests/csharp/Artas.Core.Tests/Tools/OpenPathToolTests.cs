using Artas.Core.Paths;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class OpenPathToolTests
{
    [Fact]
    public async Task OpenFolderInsideTrustedRootUsesSystemLauncher()
    {
        var rootPath = NewRoot();
        try
        {
            Directory.CreateDirectory(Path.Combine(rootPath, "docs"));
            var launcher = new FakeDesktopLauncher();
            var dispatcher = CreateDispatcher(launcher);

            var result = await dispatcher.ExecuteAsync(Request("open_folder", rootPath, "docs"), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.Equal(Path.Combine(rootPath, "docs"), launcher.OpenedPath);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task OpenOrdinaryFileUsesSystemLauncher()
    {
        var rootPath = NewRoot();
        try
        {
            var file = Path.Combine(rootPath, "notes.txt");
            await File.WriteAllTextAsync(file, "hello");
            var launcher = new FakeDesktopLauncher();
            var dispatcher = CreateDispatcher(launcher);

            var result = await dispatcher.ExecuteAsync(Request("open_file", rootPath, "notes.txt"), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.Equal(file, launcher.OpenedPath);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task ExtensionlessOpenFindsMatchingTextFile()
    {
        var rootPath = NewRoot();
        try
        {
            var file = Path.Combine(rootPath, "notes.txt");
            await File.WriteAllTextAsync(file, "hello");
            var launcher = new FakeDesktopLauncher();
            var dispatcher = CreateDispatcher(launcher);

            var result = await dispatcher.ExecuteAsync(Request("open_file", rootPath, "notes"), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.Equal(file, launcher.OpenedPath);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task DirectOpenIsFastAndAutonomousActiveContentRequiresConfirmation()
    {
        var rootPath = NewRoot();
        try
        {
            var file = Path.Combine(rootPath, "report.pdf");
            await File.WriteAllTextAsync(file, "%PDF-fake");
            var launcher = new FakeDesktopLauncher();
            var dispatcher = CreateDispatcher(launcher);
            var request = Request("open_file", rootPath, "report.pdf");

            var direct = await dispatcher.ExecuteAsync(request, CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Success, direct.Status);
            Assert.Equal(file, launcher.OpenedPath);

            launcher = new FakeDesktopLauncher();
            dispatcher = CreateDispatcher(launcher);
            var autonomousRequest = request with { Origin = ToolExecutionOrigin.AutonomousPlan };
            var pending = await dispatcher.ExecuteAsync(autonomousRequest, CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.RequiresConfirmation, pending.Status);
            Assert.Null(launcher.OpenedPath);
            Assert.NotNull(pending.ApprovalFingerprint);

            var approved = await dispatcher.ExecuteAsync(autonomousRequest with { Approval = new ToolApproval("open_file", pending.ApprovalFingerprint!) }, CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Success, approved.Status);
            Assert.Equal(file, launcher.OpenedPath);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Theory]
    [InlineData("run.sh", "#!/bin/sh\necho no")]
    [InlineData("script", "#!/usr/bin/env python3\nprint(1)")]
    public async Task ScriptsAreNotOpenedEvenWhenExtensionIsMissing(string name, string content)
    {
        var rootPath = NewRoot();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(rootPath, name), content);
            var launcher = new FakeDesktopLauncher();
            var dispatcher = CreateDispatcher(launcher);

            var result = await dispatcher.ExecuteAsync(Request("open_file", rootPath, name), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
            Assert.Null(launcher.OpenedPath);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task UnixExecutableBitIsBlockedEvenForTextSuffix()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var rootPath = NewRoot();
        try
        {
            var file = Path.Combine(rootPath, "notes.txt");
            await File.WriteAllTextAsync(file, "ordinary text");
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var launcher = new FakeDesktopLauncher();
            var dispatcher = CreateDispatcher(launcher);

            var result = await dispatcher.ExecuteAsync(Request("open_file", rootPath, "notes.txt"), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
            Assert.Null(launcher.OpenedPath);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task SensitiveAndEscapingFilesAreBlocked()
    {
        var rootPath = NewRoot();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(rootPath, ".env"), "TOKEN=x");
            var launcher = new FakeDesktopLauncher();
            var dispatcher = CreateDispatcher(launcher);

            var sensitive = await dispatcher.ExecuteAsync(Request("open_file", rootPath, ".env"), CancellationToken.None);
            var escaping = await dispatcher.ExecuteAsync(Request("open_file", rootPath, "../outside.txt"), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Blocked, sensitive.Status);
            Assert.Equal(ToolExecutionStatus.Blocked, escaping.Status);
            Assert.Null(launcher.OpenedPath);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public void XdgKnownFolderParserUsesConfiguredUserDirectory()
    {
        var home = Path.Combine(Path.GetTempPath(), "artas-xdg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(home, ".config"));
        try
        {
            File.WriteAllText(Path.Combine(home, ".config", "user-dirs.dirs"), "XDG_DOCUMENTS_DIR=\"$HOME/Документы\"\n");

            Assert.Equal(Path.Combine(home, "Документы"), KnownUserFolders.ResolveXdgFolder("documents", home));
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }


    [Fact]
    public void PathLinkResolverFollowsIntermediateDirectoryLinks()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var root = Path.Combine(Path.GetTempPath(), "artas-link-" + Guid.NewGuid().ToString("N"));
        try
        {
            var target = Path.Combine(root, "target");
            Directory.CreateDirectory(Path.Combine(target, "child"));
            Directory.CreateSymbolicLink(Path.Combine(root, "link"), target);

            Assert.Equal(Path.Combine(target, "child"), PathLinkResolver.ResolveExistingLinks(Path.Combine(root, "link", "child")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static ToolDispatcher CreateDispatcher(FakeDesktopLauncher launcher) =>
        new([new OpenFolderToolAction(launcher), new OpenFileToolAction(launcher)]);

    private static ToolExecutionRequest Request(string tool, string rootPath, string path) =>
        new(new FastIntent(tool, new Dictionary<string, object?> { ["path"] = path }, 1), TrustedRoot.Create(rootPath), null);

    private static string NewRoot()
    {
        var path = Path.Combine(Path.GetTempPath(), "artas-open-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class FakeDesktopLauncher : IDesktopLauncher
    {
        public bool CanOpenUrls => true;

        public bool CanOpenPaths => true;

        public string? OpenedPath { get; private set; }

        public string? ResolveApplication(string name) => null;

        public void OpenUrl(Uri uri)
        {
        }

        public void OpenPath(string path) => OpenedPath = path;

        public void LaunchApplication(string executablePath)
        {
        }

        public void LaunchApplication(string executablePath, IReadOnlyList<string> arguments, string? workingDirectory)
        {
        }
    }
}
