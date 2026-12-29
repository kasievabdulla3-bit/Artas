using System.Text.Json;
using Artas.Engine;
using Artas.Core.Errors;
using Artas.Execution.Contracts;
using Artas.Execution.Orchestration;
using Artas.Core.Tools;
using Artas.Infrastructure.Files;
using Artas.Infrastructure.Workspace;
using Artas.Presentation.ViewModels;

namespace Artas.UI.Tests;

public sealed class DesktopTerminalBridgeTests
{
    [Fact]
    public void CapabilityDescribesShellsAndSharedLimits()
    {
        var bridge = new DesktopTerminalBridge(new FakeTerminalSessions());
        var json = JsonSerializer.Serialize(bridge.Capability(), JsonSerializerOptions.Web);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.True(root.GetProperty("available").GetBoolean());
        Assert.Equal("base64-raw-pty-bytes", root.GetProperty("outputEncoding").GetString());
        Assert.Equal(TerminalSessionLimits.MaxInputBytes, root.GetProperty("limits").GetProperty("maxInputBytes").GetInt32());
        Assert.Equal(TerminalSessionLimits.MaxReadBytes, root.GetProperty("limits").GetProperty("maxReadBytes").GetInt32());
        Assert.Equal(5000, root.GetProperty("limits").GetProperty("maxReadWaitMs").GetInt32());
        var shells = root.GetProperty("shells").EnumerateArray().ToArray();
        Assert.True(shells.Single(shell => shell.GetProperty("shell").GetString() == "powershell").GetProperty("available").GetBoolean());
        Assert.False(shells.Single(shell => shell.GetProperty("shell").GetString() == "cmd").GetProperty("available").GetBoolean());
        Assert.False(root.GetProperty("plannerOrOperatorAccess").GetBoolean());
    }

    [Fact]
    public async Task StartReadWriteResizeStopAndCloseMapTheSessionContract()
    {
        var sessions = new FakeTerminalSessions();
        var bridge = new DesktopTerminalBridge(sessions);
        var started = Serialize(await bridge.StartAsync("/tmp/project", "powershell", 100, 30, TestContext.Current.CancellationToken));
        using (var startedDocument = JsonDocument.Parse(started))
        {
            Assert.Equal("terminal-test", startedDocument.RootElement.GetProperty("id").GetString());
            Assert.Equal("running", startedDocument.RootElement.GetProperty("status").GetString());
        }

        Assert.Equal(new TerminalSessionStartRequest("/tmp/project", ShellKind.PowerShell, 100, 30), sessions.LastStartRequest);
        var read = Serialize(await bridge.ReadAsync("terminal-test", 0, 1024, 100, TestContext.Current.CancellationToken));
        using (var readDocument = JsonDocument.Parse(read))
        {
            Assert.Equal(Convert.ToBase64String([0x41, 0x1B, 0x5B, 0x33, 0x31, 0x6D]), readDocument.RootElement.GetProperty("outputBase64").GetString());
            Assert.Equal(1, readDocument.RootElement.GetProperty("firstOutputSequence").GetInt64());
        }

        var written = Serialize(await bridge.WriteAsync("terminal-test", "echo привет\n", TestContext.Current.CancellationToken));
        using (var writtenDocument = JsonDocument.Parse(written)) Assert.True(writtenDocument.RootElement.GetProperty("accepted").GetBoolean());
        Assert.Equal("echo привет\n", System.Text.Encoding.UTF8.GetString(sessions.LastInput!));
        var resized = Serialize(bridge.Resize("terminal-test", 120, 40));
        using (var resizedDocument = JsonDocument.Parse(resized)) Assert.Equal(120, resizedDocument.RootElement.GetProperty("columns").GetInt32());
        var stopped = Serialize(await bridge.StopAsync("terminal-test", TestContext.Current.CancellationToken));
        using (var stoppedDocument = JsonDocument.Parse(stopped)) Assert.Equal("stopped", stoppedDocument.RootElement.GetProperty("snapshot").GetProperty("status").GetString());
        var closed = Serialize(bridge.Close("terminal-test"));
        using (var closedDocument = JsonDocument.Parse(closed)) Assert.True(closedDocument.RootElement.GetProperty("closed").GetBoolean());
    }

    [Fact]
    public async Task InvalidShellWaitAndBackendFailuresFailClosed()
    {
        var sessions = new FakeTerminalSessions();
        var bridge = new DesktopTerminalBridge(sessions);
        await Assert.ThrowsAsync<InvalidOperationException>(() => bridge.StartAsync("/tmp/project", "fish", 100, 30, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() => bridge.ReadAsync("missing", 0, 1024, 5001, TestContext.Current.CancellationToken));
        Assert.Equal(0, sessions.StartCount);
        sessions.ReadError = new ArtasException(ArtasErrorCode.InvalidInput, "terminal session is unknown");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => bridge.ReadAsync("missing", 0, 1024, 0, TestContext.Current.CancellationToken));
        Assert.Equal("terminal session is unknown", error.Message);
    }

    [Fact]
    public async Task PowerShellAndCmdNamesMapToWindowsShellKinds()
    {
        var sessions = new FakeTerminalSessions();
        var bridge = new DesktopTerminalBridge(sessions);
        await bridge.StartAsync("/tmp/project", "powershell", 100, 30, TestContext.Current.CancellationToken);
        Assert.Equal(ShellKind.PowerShell, sessions.LastStartRequest?.Shell);
        await bridge.StartAsync("/tmp/project", "cmd", 100, 30, TestContext.Current.CancellationToken);
        Assert.Equal(ShellKind.Cmd, sessions.LastStartRequest?.Shell);
    }

    [Fact]
    public async Task DesktopBridgeScopesTerminalStartToTheCurrentTrustedRoot()
    {
        var vm = new MainWindowViewModel(new DeterministicCommandOrchestrator(new ToolDispatcher([])));
        var sessions = new FakeTerminalSessions();
        using var channel = new DesktopChannel();
        var window = new DesktopContext(channel);
        var bridge = new DesktopBridge(window, vm, new DesktopProject(new WorkspaceService(new SafeTextFileStore())), sessions, new FakeProjectChatService(), new FakeMcpServerManager());
        vm.TrustedRootPath = "/tmp/project";
        using var correct = JsonDocument.Parse(JsonSerializer.Serialize(new { root = "/tmp/project", shell = "powershell", columns = 100, rows = 30 }));
        var value = await bridge.RunAsync("terminal.start", correct.RootElement, 0);
        Assert.NotNull(value);
        Assert.Equal(1, sessions.StartCount);
        using var wrong = JsonDocument.Parse(JsonSerializer.Serialize(new { root = "/tmp/other", shell = "powershell", columns = 100, rows = 30 }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => bridge.RunAsync("terminal.start", wrong.RootElement, 0));
        Assert.Equal(1, sessions.StartCount);
    }

    private static string Serialize(object? value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);
}
