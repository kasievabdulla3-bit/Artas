namespace Artas.Core.Tasks;

public interface ICommandQueueStore
{
    IReadOnlyList<PersistedQueuedCommand> Load(out string? errorMessage);

    bool TrySave(IReadOnlyList<PersistedQueuedCommand> commands, out string? errorMessage);

    bool TryClear(out string? errorMessage);
}
