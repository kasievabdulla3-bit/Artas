using Artas.Core.Errors;
using Artas.Core.Paths;
using Xunit;

namespace Artas.Core.Tests.Paths;

public sealed class UserFilePathResolverTests
{
    [Fact]
    public void RelativeMutationWithoutProjectFallsBackToDesktop()
    {
        Assert.True(KnownUserFolders.TryResolveKnownFolder("desktop", out var desktop));
        var resolved = UserFilePathResolver.Resolve(null, "example.txt");
        Assert.Equal(Path.GetFullPath(Path.Combine(desktop!, "example.txt")), resolved);
    }

    [Fact]
    public void DesktopAliasResolvesWithoutTrustedRoot()
    {
        Assert.True(KnownUserFolders.TryResolveKnownFolder("desktop", out var desktop));
        var resolved = UserFilePathResolver.Resolve(null, "рабочий стол/Новая папка");

        Assert.Equal(Path.GetFullPath(Path.Combine(desktop!, "Новая папка")), resolved);
    }

    [Fact]
    public void AbsolutePathInsideSelectedProjectRootUsesTrustedRootRules()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-user-path-root-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            var root = TrustedRoot.Create(rootPath);
            var inside = Path.Combine(rootPath, "notes.txt");
            Assert.Equal(Path.GetFullPath(inside), UserFilePathResolver.Resolve(root, inside));
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }
}
