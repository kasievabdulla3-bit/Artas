using Artas.Core.Hotkeys;
using Artas.Presentation.Services;
using SharpHook;
using SharpHook.Data;

namespace Artas.Engine.Services;

public sealed class SharpHookGlobalHotkeyService : IGlobalHotkeyService
{
    private readonly object _sync = new();
    private HotkeySpec _spec;
    private KeyCode _triggerKeyCode;
    private HotkeySpec? _pushToTalkSpec;
    private KeyCode? _pushToTalkKeyCode;
    private SimpleGlobalHook? _hook;
    private bool _triggerKeyDown;
    private bool _pushToTalkKeyDown;
    private bool _pushToTalkEnabled = true;
    private bool _disposed;
    private bool _paused;

    public SharpHookGlobalHotkeyService(HotkeySpec spec, string? specText = null, HotkeySpec? pushToTalkSpec = null, string? pushToTalkSpecText = null)
    {
        _spec = spec ?? throw new ArgumentNullException(nameof(spec));
        _triggerKeyCode = SharpHookKeyCodeMapper.ToKeyCode(spec);
        SpecText = string.IsNullOrWhiteSpace(specText) ? HotkeyFormatter.Canonical(spec) : specText.Trim();
        _pushToTalkSpec = pushToTalkSpec;
        if (pushToTalkSpec is not null)
        {
            _pushToTalkKeyCode = SharpHookKeyCodeMapper.ToKeyCode(pushToTalkSpec);
            PushToTalkSpecText = string.IsNullOrWhiteSpace(pushToTalkSpecText) ? HotkeyFormatter.Canonical(pushToTalkSpec) : pushToTalkSpecText.Trim();
        }
        else
        {
            PushToTalkSpecText = string.Empty;
        }
    }

    public event EventHandler? ToggleWindowRequested;

    public event EventHandler? PushToTalkStarted;

    public event EventHandler? PushToTalkEnded;

    public event EventHandler? StateChanged;

    public bool IsRunning { get; private set; }

    public bool IsPaused => _paused;

    public string SpecText { get; private set; }

    public string PushToTalkSpecText { get; private set; }

    public string? LastError { get; private set; }

    public void Start()
    {
        lock (_sync)
        {
            if (_disposed || IsRunning || _hook is not null)
            {
                return;
            }

            try
            {
                var hook = new SimpleGlobalHook();
                hook.HookEnabled += OnHookEnabled;
                hook.HookDisabled += OnHookDisabled;
                hook.KeyPressed += OnKeyPressed;
                hook.KeyReleased += OnKeyReleased;
                _hook = hook;
                var runTask = hook.RunAsync(GlobalHookType.Keyboard, true);
                _ = runTask.ContinueWith(OnHookTaskCompleted, TaskScheduler.Default);
            }
            catch (Exception ex) when (ex is HookException or InvalidOperationException or ObjectDisposedException or PlatformNotSupportedException)
            {
                LastError = SanitizeError(ex);
                CleanupHook();
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public void SetPaused(bool paused)
    {
        var endPushToTalk = false;
        lock (_sync)
        {
            if (_paused == paused)
            {
                return;
            }

            endPushToTalk = paused && _pushToTalkKeyDown;
            _paused = paused;
            _triggerKeyDown = false;
            _pushToTalkKeyDown = false;
        }

        if (endPushToTalk)
        {
            PushToTalkEnded?.Invoke(this, EventArgs.Empty);
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetPushToTalkEnabled(bool enabled)
    {
        lock (_sync)
        {
            _pushToTalkEnabled = enabled;
            if (!enabled)
            {
                _pushToTalkKeyDown = false;
            }
        }
    }

    public bool TryUpdateHotkey(HotkeySpec spec, string specText, out string? errorMessage)
    {
        ArgumentNullException.ThrowIfNull(spec);
        KeyCode keyCode;
        try
        {
            keyCode = SharpHookKeyCodeMapper.ToKeyCode(spec);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            errorMessage = ex.Message;
            return false;
        }

        lock (_sync)
        {
            if (_disposed)
            {
                errorMessage = "Локальный hook уже остановлен.";
                return false;
            }

            if (_pushToTalkSpec is not null && SameHotkey(spec, _pushToTalkSpec))
            {
                errorMessage = "Глобальная клавиша окна конфликтует с сочетанием голосового ввода.";
                return false;
            }

            _spec = spec;
            _triggerKeyCode = keyCode;
            _triggerKeyDown = false;
            SpecText = string.IsNullOrWhiteSpace(specText) ? HotkeyFormatter.Canonical(spec) : specText.Trim();
        }

        errorMessage = null;
        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool TryUpdatePushToTalkHotkey(HotkeySpec spec, string specText, out string? errorMessage)
    {
        ArgumentNullException.ThrowIfNull(spec);
        KeyCode keyCode;
        try
        {
            keyCode = SharpHookKeyCodeMapper.ToKeyCode(spec);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            errorMessage = ex.Message;
            return false;
        }

        lock (_sync)
        {
            if (_disposed)
            {
                errorMessage = "Локальный hook уже остановлен.";
                return false;
            }

            if (SameHotkey(spec, _spec))
            {
                errorMessage = "Сочетание голосового ввода конфликтует с глобальной клавишей окна.";
                return false;
            }

            _pushToTalkSpec = spec;
            _pushToTalkKeyCode = keyCode;
            _pushToTalkKeyDown = false;
            PushToTalkSpecText = string.IsNullOrWhiteSpace(specText) ? HotkeyFormatter.Canonical(spec) : specText.Trim();
        }

        errorMessage = null;
        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _disposed = true;
            CleanupHook();
        }
    }

    private void OnHookEnabled(object? sender, HookEventArgs args)
    {
        IsRunning = true;
        LastError = null;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnHookDisabled(object? sender, HookEventArgs args)
    {
        IsRunning = false;
        if (!_disposed && LastError is null)
        {
            LastError = "Локальный hook был остановлен системой.";
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnHookTaskCompleted(Task task)
    {
        if (_disposed)
        {
            return;
        }

        if (task.IsFaulted)
        {
            var exception = task.Exception?.GetBaseException();
            LastError = exception is null ? "Локальный hook остановился без диагностики." : SanitizeError(exception);
        }
        else if (!IsRunning)
        {
            LastError = "Локальный hook завершился до активации.";
        }

        IsRunning = false;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    internal Func<bool>? ExitLive { get; set; }

    private void OnKeyPressed(object? sender, KeyboardHookEventArgs args)
    {
        var modifiers = args.RawEvent.Mask;
        if (args.Data.KeyCode == KeyCode.VcF12 && modifiers.HasCtrl() && modifiers.HasShift()
            && !modifiers.HasAlt() && !modifiers.HasMeta() && ExitLive?.Invoke() == true)
        {
            args.SuppressEvent = true;
            return;
        }

        // Visibility toggles and explicit push-to-talk activation are harmless, and accessibility/remapping tools legitimately synthesize input.
        bool toggle = false;
        bool pushToTalk = false;
        bool pushToTalkTrigger = false;
        lock (_sync)
        {
            if (_paused)
            {
                return;
            }

            var mask = args.RawEvent.Mask;
            if (args.Data.KeyCode == _triggerKeyCode
                && HotkeyMatcher.ModifiersMatch(_spec, mask.HasCtrl(), mask.HasAlt(), mask.HasShift(), mask.HasMeta())
                && !_triggerKeyDown)
            {
                _triggerKeyDown = true;
                toggle = true;
            }
            else if (_pushToTalkSpec is not null
                && args.Data.KeyCode == _pushToTalkKeyCode
                && HotkeyMatcher.ModifiersMatch(_pushToTalkSpec, mask.HasCtrl(), mask.HasAlt(), mask.HasShift(), mask.HasMeta())
                && _pushToTalkEnabled)
            {
                pushToTalkTrigger = true;
                if (!_pushToTalkKeyDown)
                {
                    _pushToTalkKeyDown = true;
                    pushToTalk = true;
                }
            }
        }

        if (toggle)
        {
            args.SuppressEvent = true;
            ToggleWindowRequested?.Invoke(this, EventArgs.Empty);
        }
        else if (pushToTalkTrigger)
        {
            args.SuppressEvent = true;
            if (pushToTalk)
            {
                PushToTalkStarted?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private void OnKeyReleased(object? sender, KeyboardHookEventArgs args)
    {
        var endPushToTalk = false;
        lock (_sync)
        {
            if (args.Data.KeyCode == _triggerKeyCode)
            {
                _triggerKeyDown = false;
            }

            if (_pushToTalkKeyCode is not null && args.Data.KeyCode == _pushToTalkKeyCode && _pushToTalkKeyDown)
            {
                _pushToTalkKeyDown = false;
                endPushToTalk = !_paused;
            }
        }

        if (endPushToTalk)
        {
            args.SuppressEvent = true;
            PushToTalkEnded?.Invoke(this, EventArgs.Empty);
        }
    }

    private void CleanupHook()
    {
        if (_hook is null)
        {
            return;
        }

        try
        {
            _hook.Dispose();
        }
        catch (Exception ex) when (ex is ObjectDisposedException or HookException or InvalidOperationException)
        {
        }

        _hook = null;
        IsRunning = false;
    }

    private static bool SameHotkey(HotkeySpec left, HotkeySpec right) =>
        left.VirtualKey == right.VirtualKey && left.Modifiers.SetEquals(right.Modifiers);

    private static string SanitizeError(Exception exception)
    {
        var message = exception.Message.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (message.Length > 160)
        {
            message = message[..160] + "…";
        }

        return message;
    }
}
