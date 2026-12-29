using Artas.Core.Hotkeys;

namespace Artas.Presentation.Services;

public interface IGlobalHotkeyService : IDisposable
{
    event EventHandler? ToggleWindowRequested;

    event EventHandler? PushToTalkStarted;

    event EventHandler? PushToTalkEnded;

    event EventHandler? StateChanged;

    bool IsRunning { get; }

    bool IsPaused { get; }

    string SpecText { get; }

    string PushToTalkSpecText { get; }

    string? LastError { get; }

    void Start();

    void SetPaused(bool paused);

    void SetPushToTalkEnabled(bool enabled);

    bool TryUpdateHotkey(HotkeySpec spec, string specText, out string? errorMessage);

    bool TryUpdatePushToTalkHotkey(HotkeySpec spec, string specText, out string? errorMessage);
}
