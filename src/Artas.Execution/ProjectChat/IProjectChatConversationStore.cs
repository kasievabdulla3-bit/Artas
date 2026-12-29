namespace Artas.Execution.ProjectChat;

public interface IProjectChatConversationStore
{
    ProjectChatConversationStoreLoadResult Load();

    bool TrySave(IReadOnlyList<ProjectChatStoredConversation> conversations, out string diagnostic);
}
