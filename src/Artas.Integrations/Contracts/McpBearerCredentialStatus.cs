namespace Artas.Integrations.Contracts;

public sealed record McpBearerCredentialStatus(bool Enabled, bool SecretPresent, bool StoreAvailable, string BackendName, string Diagnostic);

public sealed record McpBearerCredentialMutationResult(bool Success, string Message);
