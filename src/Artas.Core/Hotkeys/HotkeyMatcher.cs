namespace Artas.Core.Hotkeys;

public static class HotkeyMatcher
{
    public static bool Matches(HotkeySpec spec, int virtualKey, bool ctrl, bool alt, bool shift, bool meta) =>
        spec.VirtualKey == virtualKey && ModifiersMatch(spec, ctrl, alt, shift, meta);

    public static bool ModifiersMatch(HotkeySpec spec, bool ctrl, bool alt, bool shift, bool meta) =>
        spec.Modifiers.Contains("ctrl") == ctrl
        && spec.Modifiers.Contains("alt") == alt
        && spec.Modifiers.Contains("shift") == shift
        && spec.Modifiers.Contains("win") == meta;
}
