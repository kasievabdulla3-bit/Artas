namespace Artas.Automation.Contracts;

public interface IProcessController
{
    bool IsProcessControlAvailable { get; }

    bool IsOwnedByCurrentUser(ProcessIdentity process);

    Task<IReadOnlyList<ProcessIdentity>> ListProcessesAsync(CancellationToken cancellationToken);

    Task<bool> TerminateAsync(ProcessIdentity process, CancellationToken cancellationToken);
}
