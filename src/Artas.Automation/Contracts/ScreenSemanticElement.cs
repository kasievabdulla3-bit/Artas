namespace Artas.Automation.Contracts;

public sealed record ScreenSemanticElement(string Name, string Role, bool Enabled, string? Value = null);
