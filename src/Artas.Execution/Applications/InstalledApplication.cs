namespace Artas.Execution.Applications;

public sealed record InstalledApplication(string Name, string Target, string Source, string Kind, IReadOnlyList<string>? TrustedLaunchArguments = null, string? TrustedLauncherPath = null);
