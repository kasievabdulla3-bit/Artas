using Artas.Core.Paths;
using Xunit;

namespace Artas.Core.Tests.Configuration;

public sealed class ArtasPathsTests
{
    [Fact]
    public void StandaloneUsesAdjacentDataAndModels()
    {
        var root = Path.GetFullPath("Папка с пробелами");
        var data = ArtasPaths.ResolveDataDirectory(root, "relative");
        Assert.Equal(Path.Combine(root, "data"), data);
        Assert.Equal(root, ArtasPaths.ModelRoot(data));
    }

    [Fact]
    public void PackagedEngineFindsDesktopRoot()
    {
        var root = Directory.CreateTempSubdirectory("artas-layout-");
        try
        {
            File.WriteAllBytes(Path.Combine(root.FullName, "Artas.exe"), []);
            var engine = Directory.CreateDirectory(Path.Combine(root.FullName, "engine"));
            Assert.Equal(Path.Combine(root.FullName, "data"), ArtasPaths.ResolveDataDirectory(engine.FullName, null));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void IsolatedTestDoesNotUseReleaseModelFiles()
    {
        var profile = Path.GetFullPath("test-profile");
        var data = ArtasPaths.ResolveDataDirectory(AppContext.BaseDirectory, profile);
        Assert.Equal(profile, data);
        Assert.Equal(profile, ArtasPaths.ModelRoot(data));
    }
}
