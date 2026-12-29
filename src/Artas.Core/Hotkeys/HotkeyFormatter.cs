namespace Artas.Core.Hotkeys;

public static class HotkeyFormatter
{
    private static readonly string[] ModifierOrder = ["ctrl", "alt", "shift", "win"];

    public static string Canonical(HotkeySpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return string.Join("+", ModifierOrder.Where(spec.Modifiers.Contains).Append(spec.Key));
    }
}
