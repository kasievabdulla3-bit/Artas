using Artas.Core.Paths;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Paths;

public sealed class SensitivePathGuardTests
{
    [Theory]
    [InlineData(".env")]
    [InlineData(".env.local")]
    [InlineData("id_rsa")]
    [InlineData("id_ed25519.pub")]
    [InlineData("credentials")]
    [InlineData(".git-credentials")]
    [InlineData("server.pem")]
    [InlineData("certificate.pfx")]
    [InlineData("vault.kdbx")]
    public void DirectSecretPathsAreRejected(string name)
    {
        Assert.NotNull(SensitivePathGuard.GetReason(Path.Combine("/tmp/project", name)));
    }

    [Theory]
    [InlineData("/tmp/project/.ssh/config")]
    [InlineData("/tmp/project/.aws/credentials")]
    [InlineData("/tmp/project/.kube/config")]
    public void CredentialStoreComponentsAreRejected(string path)
    {
        Assert.NotNull(SensitivePathGuard.GetReason(path));
    }

    [Fact]
    public async Task DirectReadOfEnvFileIsBlockedBeforeContentAccess()
    {
        var rootPath = NewRoot();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(rootPath, ".env"), "API_KEY=secret");
            var dispatcher = new ToolDispatcher([new CreateFileToolAction()]);

            var result = await dispatcher.ExecuteAsync(Request("create_file", ".env", "x", rootPath), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
            Assert.Contains("secret", result.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task RecursiveDeleteRejectsTreeContainingSecretAndDoesNotDeleteIt()
    {
        var rootPath = NewRoot();
        try
        {
            var folder = Path.Combine(rootPath, "folder");
            Directory.CreateDirectory(folder);
            var secretPath = Path.Combine(folder, ".env");
            await File.WriteAllTextAsync(secretPath, "TOKEN=secret");
            var dispatcher = new ToolDispatcher([new DeletePathToolAction()]);

            var result = await dispatcher.ExecuteAsync(Request("delete_path", "folder", null, rootPath), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
            Assert.True(File.Exists(secretPath));
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task RecursiveMoveRejectsNestedCredentialStore()
    {
        var rootPath = NewRoot();
        try
        {
            var store = Path.Combine(rootPath, "folder", ".ssh");
            Directory.CreateDirectory(store);
            await File.WriteAllTextAsync(Path.Combine(store, "config"), "host x");
            var dispatcher = new ToolDispatcher([new MovePathToolAction()]);

            var result = await dispatcher.ExecuteAsync(Request("move_path", "folder", "target", rootPath), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task OrdinaryProjectFilesRemainAllowed()
    {
        var rootPath = NewRoot();
        try
        {
            var action = new CreateFileToolAction();
            var validation = await action.ValidateAsync(Request("create_file", "notes.txt", "hello", rootPath), CancellationToken.None);

            Assert.Equal(ToolValidationStatus.Allowed, validation.Status);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    private static string NewRoot()
    {
        var path = Path.Combine(Path.GetTempPath(), "artas-sensitive-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static ToolExecutionRequest Request(string tool, string path, string? contentOrTarget, string rootPath)
    {
        var args = new Dictionary<string, object?> { ["path"] = path };
        if (contentOrTarget is not null)
        {
            if (tool == "move_path")
            {
                args["source"] = path;
                args["destination"] = contentOrTarget;
                args.Remove("path");
            }
            else
            {
                args["content"] = contentOrTarget;
            }
        }

        return new ToolExecutionRequest(new FastIntent(tool, args, 1), TrustedRoot.Create(rootPath), null);
    }
}
