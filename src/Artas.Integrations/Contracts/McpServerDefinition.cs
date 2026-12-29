namespace Artas.Integrations.Contracts;

public sealed record McpServerDefinition(
    string Id,
    string DisplayName,
    string Command,
    IReadOnlyList<string> Arguments,
    bool Enabled,
    McpTrustLevel TrustLevel,
    string? WorkingDirectory,
    int TimeoutSeconds,
    McpTransportKind Transport = McpTransportKind.Stdio,
    string? Url = null,
    bool UseBearerCredential = false);
