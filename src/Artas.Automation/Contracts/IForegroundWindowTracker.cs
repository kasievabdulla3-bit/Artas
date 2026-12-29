namespace Artas.Automation.Contracts;

public interface IForegroundWindowTracker
{
    WindowInfo? LastExternalWindow { get; }

    string? UnavailableReason { get; }
}
