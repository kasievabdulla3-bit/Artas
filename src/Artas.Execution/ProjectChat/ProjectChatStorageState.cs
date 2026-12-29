namespace Artas.Execution.ProjectChat;

public sealed record ProjectChatStorageState(
    bool Configured,
    bool Active,
    bool MemoryOnly,
    string Diagnostic);
