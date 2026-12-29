namespace Artas.Automation.Contracts;

public sealed record ProcessIdentity(int Pid, long StartTimeTicks, string Name, int OwnerUid, int ParentPid, string State);
