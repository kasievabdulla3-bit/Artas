namespace Artas.Core.Models;

public static class ModelStoragePathResolver
{
    public static string ResolveDownloadedModelsDirectory(string dataDirectory, string applicationBaseDirectory, bool isWindows)
    {
        var baseDirectory = isWindows ? applicationBaseDirectory : dataDirectory;
        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            throw new ArgumentException("Model storage base directory must not be empty.");
        }

        return Path.GetFullPath(Path.Combine(baseDirectory, "models"));
    }
}
