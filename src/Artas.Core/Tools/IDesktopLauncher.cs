namespace Artas.Core.Tools;

public interface IDesktopLauncher
{
    bool CanOpenUrls { get; }

    bool CanOpenPaths { get; }

    string? ResolveApplication(string name);

    void OpenUrl(Uri uri);

    void OpenPath(string path);

    void LaunchApplication(string executablePath);

    void LaunchApplication(string executablePath, IReadOnlyList<string> arguments, string? workingDirectory);
}
