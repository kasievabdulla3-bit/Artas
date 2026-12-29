namespace Artas.Execution.Orchestration;

public sealed class AutonomousExecutionControl
{
    private volatile bool _pauseRequested;

    public bool IsPauseRequested => _pauseRequested;

    public void RequestPause() => _pauseRequested = true;
}
