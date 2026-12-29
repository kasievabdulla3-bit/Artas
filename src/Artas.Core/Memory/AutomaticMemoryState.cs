namespace Artas.Core.Memory;

public sealed class AutomaticMemoryState
{
    private int _incognitoEnabled;

    public bool IsIncognitoEnabled => Volatile.Read(ref _incognitoEnabled) != 0;

    public bool AutomaticMemoryEnabled => !IsIncognitoEnabled;

    public void SetIncognitoEnabled(bool enabled) => Volatile.Write(ref _incognitoEnabled, enabled ? 1 : 0);
}
