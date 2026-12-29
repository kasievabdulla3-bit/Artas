namespace Artas.Engine.Services;

public sealed class ApplicationVisibilityState
{
    private volatile bool _isWindowVisible = true;

    public bool IsWindowVisible
    {
        get => _isWindowVisible;
        set => _isWindowVisible = value;
    }
}
