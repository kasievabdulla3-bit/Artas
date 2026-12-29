using Artas.Execution.Contracts;
using Artas.Execution.Guards;
using Xunit;

namespace Artas.Core.Tests.Execution;

public sealed class ShellCommandGuardTests : IDisposable
{
    private readonly string _rootPath = Path.Combine(Path.GetTempPath(), "artas-guard-tests-" + Guid.NewGuid().ToString("N"));

    public ShellCommandGuardTests() => Directory.CreateDirectory(_rootPath);

    [Fact]
    public void Evaluate_BlocksEncodedPowerShellExecution()
    {
        var report = Evaluate("powershell -enc SQBFAFgA");

        Assert.Equal(CommandRisk.Blocked, report.Risk);
        Assert.Equal(CommandBlockReason.DangerousOrObfuscatedCommand, report.BlockReason);
        Assert.Contains("cannot be proven", report.Explanation);
    }

    [Fact]
    public void Evaluate_BlocksAbsolutePathOutsideTrustedRoot()
    {
        var outside = Path.Combine(Path.GetTempPath(), "outside-secret.txt");
        var report = Evaluate($"cat \"{outside}\"");

        Assert.Equal(CommandRisk.Blocked, report.Risk);
        Assert.Equal(CommandBlockReason.PathOutsideTrustedRoot, report.BlockReason);
    }

    [Fact]
    public void Evaluate_DestructiveProjectCommandRequiresHighRiskConfirmation()
    {
        var report = Evaluate("rm -rf ./bin");

        Assert.Equal(CommandRisk.High, report.Risk);
        Assert.Equal(CommandBlockReason.None, report.BlockReason);
        Assert.Contains("confirmation", report.Explanation);
    }

    [Fact]
    public void Evaluate_AllowsRelativeRedirectInsideTrustedRoot()
    {
        var report = Evaluate("echo hi > out.txt");

        Assert.NotEqual(CommandRisk.Blocked, report.Risk);
    }

    [Fact]
    public void Evaluate_AllowsAbsolutePathInsideTrustedRoot()
    {
        var inside = Path.Combine(_rootPath, "out.txt");
        var report = Evaluate($"echo hi > \"{inside}\"");

        Assert.NotEqual(CommandRisk.Blocked, report.Risk);
    }

    [Fact]
    public void Evaluate_BlocksWorkspaceParentEscape()
    {
        var outside = Path.Combine(_rootPath, "..", "outside.txt");
        var report = Evaluate($"cat \"{outside}\"");

        Assert.Equal(CommandRisk.Blocked, report.Risk);
    }

    [Fact]
    public void Evaluate_SingleFileRemovalRequiresHighRiskConfirmation()
    {
        var report = Evaluate("rm important.txt");

        Assert.Equal(CommandRisk.High, report.Risk);
        Assert.Equal(CommandBlockReason.None, report.BlockReason);
    }

    [Fact]
    public void Evaluate_BlocksCredentialAccess()
    {
        var report = Evaluate("cat ~/.ssh/id_rsa");

        Assert.Equal(CommandRisk.Blocked, report.Risk);
        Assert.Equal(CommandBlockReason.SecretOrCredentialAccess, report.BlockReason);
    }

    [Theory]
    [InlineData("cat .artas/undo/state.json")]
    [InlineData("cat scan/.artas_duplicate_quarantine/copy.txt")]
    [InlineData("rm ./important.txt")]
    public void Evaluate_BlocksOrConfirmsRelativeHiddenAndCurrentPaths(string command)
    {
        var report = Evaluate(command);

        if (command.StartsWith("rm", StringComparison.Ordinal))
        {
            Assert.Equal(CommandRisk.High, report.Risk);
        }
        else
        {
            Assert.Equal(CommandRisk.Blocked, report.Risk);
            Assert.Equal(CommandBlockReason.ReservedRecoveryStateAccess, report.BlockReason);
        }
    }

    private CommandGuardReport Evaluate(string command) =>
        new ShellCommandGuard().Evaluate(new ShellCommandRequest(_rootPath, ShellKind.Cmd, command, TimeSpan.FromSeconds(5), UserApproved: true));

    public void Dispose()
    {
        if (Directory.Exists(_rootPath))
        {
            Directory.Delete(_rootPath, recursive: true);
        }
    }
}
