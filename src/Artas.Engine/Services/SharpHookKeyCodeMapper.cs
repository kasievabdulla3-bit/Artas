using Artas.Core.Hotkeys;
using SharpHook.Data;

namespace Artas.Engine.Services;

public static class SharpHookKeyCodeMapper
{
    public static KeyCode ToKeyCode(HotkeySpec spec)
    {
        var key = spec.Key;
        if (key.Length == 1 && char.IsAsciiLetterOrDigit(key[0]))
        {
            return Enum.Parse<KeyCode>("Vc" + char.ToUpperInvariant(key[0]));
        }

        if (key.Length is >= 2 and <= 3 && key[0] == 'f' && int.TryParse(key[1..], out var functionNumber) && functionNumber is >= 1 and <= 24)
        {
            return Enum.Parse<KeyCode>("VcF" + functionNumber.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        return key switch
        {
            "space" => KeyCode.VcSpace,
            "enter" => KeyCode.VcEnter,
            "esc" or "escape" => KeyCode.VcEscape,
            "tab" => KeyCode.VcTab,
            "backspace" => KeyCode.VcBackspace,
            "delete" => KeyCode.VcDelete,
            "insert" => KeyCode.VcInsert,
            "home" => KeyCode.VcHome,
            "end" => KeyCode.VcEnd,
            "pageup" => KeyCode.VcPageUp,
            "pagedown" => KeyCode.VcPageDown,
            "up" => KeyCode.VcUp,
            "down" => KeyCode.VcDown,
            "left" => KeyCode.VcLeft,
            "right" => KeyCode.VcRight,
            "caps_lock" => KeyCode.VcCapsLock,
            "scroll_lock" => KeyCode.VcScrollLock,
            "pause" => KeyCode.VcPause,
            "print_screen" => KeyCode.VcPrintScreen,
            "num_lock" => KeyCode.VcNumLock,
            "backquote" or "`" => KeyCode.VcBackQuote,
            _ => throw new InvalidOperationException("Validated hotkey key has no SharpHook mapping: " + key),
        };
    }
}
