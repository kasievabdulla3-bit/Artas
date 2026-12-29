namespace Artas.Execution.Contracts;

public static class TerminalSessionLimits
{
    public const int MaxActiveSessions = 4;
    public const int MaxRetainedSessions = 16;
    public const int MaxInputBytes = 8192;
    public const int MaxReadBytes = 64 * 1024;
    public const int MinColumns = 20;
    public const int MaxColumns = 500;
    public const int MinRows = 5;
    public const int MaxRows = 200;
    public static readonly TimeSpan MaxReadWait = TimeSpan.FromSeconds(5);
}
