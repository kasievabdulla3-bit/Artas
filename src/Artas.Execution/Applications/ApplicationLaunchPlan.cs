namespace Artas.Execution.Applications;

internal sealed record ApplicationLaunchPlan(string DisplayName, string ExecutablePath, IReadOnlyList<string> Arguments, string? WorkingDirectory, string Source, string DefinitionState, bool UsesDesktopEntry, bool UntrustedDefinition, bool TrustedArguments = false, bool UsesIndirectLauncher = false);
