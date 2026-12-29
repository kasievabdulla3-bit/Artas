namespace Artas.Execution.Contracts;

public enum CommandBlockReason
{
    None,
    EmptyCommand,
    InvalidCommand,
    DangerousOrObfuscatedCommand,
    PathOutsideTrustedRoot,
    UnsafeLinkInPath,
    SecretOrCredentialAccess,
    ReservedRecoveryStateAccess,
    SandboxUnavailable,
}
