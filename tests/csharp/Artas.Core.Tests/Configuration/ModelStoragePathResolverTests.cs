using Artas.Core.Models;
using Xunit;

namespace Artas.Core.Tests.Configuration;

public sealed class ModelStoragePathResolverTests
{
    [Fact]
    public void WindowsUsesApplicationBaseModelsDirectory()
    {
        var resolved = ModelStoragePathResolver.ResolveDownloadedModelsDirectory(
            @"C:\Users\alice\AppData\Roaming\artas",
            @"D:\Tools\Artas",
            isWindows: true);

        Assert.Equal(Path.GetFullPath(Path.Combine(@"D:\Tools\Artas", "models")), resolved);
    }

    [Fact]
    public void NonWindowsUsesUserDataModelsDirectory()
    {
        var resolved = ModelStoragePathResolver.ResolveDownloadedModelsDirectory(
            "/home/alice/.config/artas",
            "/opt/artas",
            isWindows: false);

        Assert.Equal(Path.GetFullPath(Path.Combine("/home/alice/.config/artas", "models")), resolved);
    }
}
