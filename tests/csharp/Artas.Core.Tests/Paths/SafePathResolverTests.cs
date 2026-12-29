using Artas.Core.Errors;
using Artas.Core.Paths;
using Xunit;

namespace Artas.Core.Tests.Paths;

public sealed class SafePathResolverTests : IDisposable
{
    private readonly string _rootPath = Path.Combine(Path.GetTempPath(), "artas-tests-" + Guid.NewGuid().ToString("N"));

    public SafePathResolverTests() => Directory.CreateDirectory(_rootPath);

    [Fact]
    public void ResolveWithin_AcceptsFileInsideRoot()
    {
        var root = TrustedRoot.Create(_rootPath);
        var resolved = SafePathResolver.ResolveWithin(root, "project/file.txt");

        Assert.Equal(Path.GetFullPath(Path.Combine(root.FullPath, "project/file.txt")), resolved);
    }

    [Fact]
    public void ResolveWithin_RejectsParentEscape()
    {
        var root = TrustedRoot.Create(_rootPath);

        var ex = Assert.Throws<ArtasException>(() => SafePathResolver.ResolveWithin(root, "../outside.txt"));

        Assert.Equal(ArtasErrorCode.PathOutsideTrustedRoot, ex.Code);
    }

    [Fact]
    public void ResolveWithin_RejectsAbsoluteOutsidePath()
    {
        var root = TrustedRoot.Create(_rootPath);
        var outside = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "outside-artas-test.txt"));

        var ex = Assert.Throws<ArtasException>(() => SafePathResolver.ResolveWithin(root, outside));

        Assert.Equal(ArtasErrorCode.PathOutsideTrustedRoot, ex.Code);
    }

    [Fact]
    public void ResolveWithin_RejectsSymlinkInsideRoot()
    {
        var outside = Path.Combine(Path.GetTempPath(), "artas-link-target-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        var link = Path.Combine(_rootPath, "linked");
        Directory.CreateSymbolicLink(link, outside);
        var root = TrustedRoot.Create(_rootPath);

        var ex = Assert.Throws<ArtasException>(() => SafePathResolver.ResolveWithin(root, "linked/file.txt"));

        Assert.Equal(ArtasErrorCode.PathUsesUnsafeLink, ex.Code);
        Directory.Delete(outside, recursive: true);
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootPath))
        {
            Directory.Delete(_rootPath, recursive: true);
        }
    }
}
