namespace Artas.Core.Hotkeys;

public sealed record HotkeySpec(IReadOnlySet<string> Modifiers, string Key, int VirtualKey)
{
    private static readonly Dictionary<string, int> NamedVirtualKeys = CreateNamedVirtualKeys();

    public static HotkeySpec Parse(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new FormatException("Hotkey is empty.");
        }

        var clean = value.ToLowerInvariant().Replace("<", string.Empty, StringComparison.Ordinal).Replace(">", string.Empty, StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal);
        var parts = clean.Split('+', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            throw new FormatException("Hotkey is empty.");
        }

        var modifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < parts.Length - 1; i++)
        {
            var modifier = parts[i] switch
            {
                "control" => "ctrl",
                "cmd" or "meta" => "win",
                var other => other,
            };
            if (modifier is not ("ctrl" or "alt" or "shift" or "win"))
            {
                throw new FormatException($"Unknown hotkey modifier '{parts[i]}'.");
            }

            modifiers.Add(modifier);
        }

        var trigger = parts[^1];
        int virtualKey;
        if (NamedVirtualKeys.TryGetValue(trigger, out var namedKey))
        {
            virtualKey = namedKey;
        }
        else if (trigger.Length == 1 && char.IsAscii(trigger[0]) && char.IsLetterOrDigit(trigger[0]))
        {
            virtualKey = char.ToUpperInvariant(trigger[0]);
        }
        else
        {
            throw new FormatException($"Unknown hotkey key '{trigger}'.");
        }

        if (modifiers.Count == 0 && virtualKey is not (>= 0x70 and <= 0x87) && virtualKey is not (0x91 or 0x13))
        {
            throw new FormatException("Hotkey needs at least one modifier unless it is a function, scroll-lock or pause key.");
        }

        return new HotkeySpec(modifiers, trigger, virtualKey);
    }

    public override string ToString() => string.Join("+", Modifiers.Order(StringComparer.OrdinalIgnoreCase).Append(Key));

    private static Dictionary<string, int> CreateNamedVirtualKeys()
    {
        var keys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["space"] = 0x20,
            ["enter"] = 0x0D,
            ["esc"] = 0x1B,
            ["escape"] = 0x1B,
            ["tab"] = 0x09,
            ["backspace"] = 0x08,
            ["delete"] = 0x2E,
            ["insert"] = 0x2D,
            ["home"] = 0x24,
            ["end"] = 0x23,
            ["pageup"] = 0x21,
            ["pagedown"] = 0x22,
            ["up"] = 0x26,
            ["down"] = 0x28,
            ["left"] = 0x25,
            ["right"] = 0x27,
            ["caps_lock"] = 0x14,
            ["scroll_lock"] = 0x91,
            ["pause"] = 0x13,
            ["print_screen"] = 0x2C,
            ["num_lock"] = 0x90,
            ["backquote"] = 0xC0,
            ["`"] = 0xC0,
        };
        for (var i = 1; i <= 24; i++)
        {
            keys["f" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)] = 0x6F + i;
        }

        return keys;
    }
}
