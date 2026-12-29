namespace Artas.Core.Paths;

public static class ArtasReservedPathNames
{
    public const string InternalStateDirectoryName = ".artas";
    public const string DuplicateQuarantineDirectoryName = ".artas_duplicate_quarantine";

    public static bool IsReservedComponent(string component) =>
        string.Equals(component, InternalStateDirectoryName, StringComparison.OrdinalIgnoreCase)
        || string.Equals(component, DuplicateQuarantineDirectoryName, StringComparison.OrdinalIgnoreCase);

    public static bool ContainsReservedComponent(string path) =>
        path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(IsReservedComponent);

    public static bool ContainsInternalStateComponent(string path) =>
        path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(component => string.Equals(component, InternalStateDirectoryName, StringComparison.OrdinalIgnoreCase));

    public static bool ContainsDuplicateQuarantineComponent(string path) =>
        path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(component => string.Equals(component, DuplicateQuarantineDirectoryName, StringComparison.OrdinalIgnoreCase));
}
