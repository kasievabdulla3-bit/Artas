namespace Artas.Core.Paths;

/// <summary>Desktop sets the profile explicitly. The standalone fallback never depends on the working directory.</summary>
public static class ArtasPaths
{
    public static string DataDirectory => ResolveDataDirectory(
        AppContext.BaseDirectory, Environment.GetEnvironmentVariable("ARTAS_DATA_DIRECTORY"));

    public static string ResolveDataDirectory(string executableDirectory, string? profile)
    {
        if (!string.IsNullOrWhiteSpace(profile) && Path.IsPathFullyQualified(profile) &&
            (!OperatingSystem.IsWindows() || !profile.StartsWith(@"\\", StringComparison.Ordinal)))
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile));
        }

        var folder = new DirectoryInfo(executableDirectory);
        if (folder.Name.Equals("engine", StringComparison.OrdinalIgnoreCase) && folder.Parent is { } parent &&
            File.Exists(Path.Combine(parent.FullName, "Artas.exe")))
        {
            folder = parent;
        }
        return Path.Combine(folder.FullName, "data");
    }

    public static string ModelRoot(string dataDirectory)
    {
        // Private test profiles own their model tree as well.
        var directory = new DirectoryInfo(dataDirectory);
        return directory.Name.Equals("data", StringComparison.OrdinalIgnoreCase) && directory.Parent is { } parent
            ? parent.FullName
            : directory.FullName;
    }

    public static string TemporaryDirectory =>
        Directory.CreateDirectory(Path.Combine(DataDirectory, "tmp")).FullName;
}
