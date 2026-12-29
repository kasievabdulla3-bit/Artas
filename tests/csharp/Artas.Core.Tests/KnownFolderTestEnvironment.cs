using Xunit;

[assembly: AssemblyFixture(typeof(Artas.Core.Tests.KnownFolderTestEnvironment))]

namespace Artas.Core.Tests;

public sealed class KnownFolderTestEnvironment : IDisposable
{
    public KnownFolderTestEnvironment()
    {
        Root = Path.Combine(Path.GetTempPath(), "artas-known-folders-" + Guid.NewGuid().ToString("N"));
        foreach (var key in new[] { "desktop", "documents", "downloads", "pictures", "videos", "music" })
        {
            Directory.CreateDirectory(Path.Combine(Root, key));
        }

        Environment.SetEnvironmentVariable("ARTAS_ENABLE_TEST_HOOKS", "1");
        Environment.SetEnvironmentVariable("ARTAS_TEST_KNOWN_FOLDER_ROOT", Root);
    }

    public string Root { get; }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("ARTAS_TEST_KNOWN_FOLDER_ROOT", null);
        Environment.SetEnvironmentVariable("ARTAS_ENABLE_TEST_HOOKS", null);
        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
