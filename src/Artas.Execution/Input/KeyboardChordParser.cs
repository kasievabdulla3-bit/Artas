namespace Artas.Execution.Input;

public static class KeyboardChordParser
{
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
    {
        ["ctrl"] = "ctrl", ["control"] = "ctrl", ["ctl"] = "ctrl",
        ["plus"] = "plus", ["minus"] = "minus",
        ["media_play_pause"] = "media_play_pause", ["media_next"] = "media_next", ["media_previous"] = "media_previous", ["media_stop"] = "media_stop",
        ["shift"] = "shift", ["alt"] = "alt", ["option"] = "alt",
        ["win"] = "cmd", ["windows"] = "cmd", ["cmd"] = "cmd", ["super"] = "cmd", ["meta"] = "cmd",
        ["enter"] = "enter", ["return"] = "enter", ["esc"] = "escape", ["escape"] = "escape",
        ["space"] = "space", ["spacebar"] = "space", ["tab"] = "tab",
        ["backspace"] = "backspace", ["delete"] = "delete", ["del"] = "delete",
        ["insert"] = "insert", ["ins"] = "insert", ["home"] = "home", ["end"] = "end",
        ["pageup"] = "page_up", ["page_up"] = "page_up", ["pagedown"] = "page_down", ["page_down"] = "page_down",
        ["up"] = "up", ["down"] = "down", ["left"] = "left", ["right"] = "right",
        ["контрл"] = "ctrl", ["ctrlл"] = "ctrl", ["шифт"] = "shift", ["альт"] = "alt", ["вин"] = "cmd",
        ["энтер"] = "enter", ["ввод"] = "enter", ["эскейп"] = "escape", ["ескейп"] = "escape",
        ["пробел"] = "space", ["таб"] = "tab", ["табуляция"] = "tab", ["бэкспейс"] = "backspace",
        ["дел"] = "delete", ["удалить"] = "delete", ["хоум"] = "home", ["энд"] = "end",
        ["вверх"] = "up", ["вниз"] = "down", ["влево"] = "left", ["вправо"] = "right",
        ["а"] = "a", ["в"] = "v", ["с"] = "c", ["х"] = "x", ["з"] = "z", ["у"] = "y",
        ["ф"] = "f", ["п"] = "p", ["н"] = "n", ["о"] = "o", ["л"] = "l", ["д"] = "d",
        ["т"] = "t", ["к"] = "k", ["е"] = "e", ["и"] = "i", ["м"] = "m", ["р"] = "r", ["г"] = "g",
    };

    private static readonly HashSet<string> Modifiers = ["ctrl", "shift", "alt", "cmd"];
    private static readonly HashSet<string>[] RiskyCombos =
    [
        ["alt", "f4"], ["ctrl", "w"], ["ctrl", "shift", "w"], ["ctrl", "alt", "delete"],
        ["ctrl", "shift", "escape"], ["ctrl", "escape"],
        ["cmd", "tab"], ["cmd", "r"], ["ctrl", "shift", "delete"], ["alt", "space"],
    ];

    static KeyboardChordParser()
    {
        for (var index = 1; index <= 12; index++)
        {
            Aliases[$"f{index}"] = $"f{index}";
        }
    }

    public static bool TryParse(string? specification, out IReadOnlyList<string> keys, out string? error)
    {
        keys = [];
        error = null;
        var specificationText = (specification ?? string.Empty).Trim().ToLowerInvariant()
            .Replace("стрелка вверх", "up", StringComparison.Ordinal)
            .Replace("стрелку вверх", "up", StringComparison.Ordinal)
            .Replace("стрелка вниз", "down", StringComparison.Ordinal)
            .Replace("стрелку вниз", "down", StringComparison.Ordinal)
            .Replace("стрелка влево", "left", StringComparison.Ordinal)
            .Replace("стрелку влево", "left", StringComparison.Ordinal)
            .Replace("стрелка вправо", "right", StringComparison.Ordinal)
            .Replace("стрелку вправо", "right", StringComparison.Ordinal);
        var raw = string.Join('+', specificationText.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        if (raw.Length == 0 || raw.Length > 80 || raw.Any(char.IsControl))
        {
            error = "Invalid keyboard chord.";
            return false;
        }

        var pieces = raw.Split('+', StringSplitOptions.RemoveEmptyEntries);
        if (pieces.Length is 0 or > 4)
        {
            error = "A keyboard chord must contain 1-4 keys.";
            return false;
        }

        var parsed = new List<string>();
        foreach (var piece in pieces)
        {
            var canonical = Aliases.GetValueOrDefault(piece);
            if (canonical is null && piece.Length == 1 && char.IsAsciiLetterOrDigit(piece[0]))
            {
                canonical = piece;
            }

            if (canonical is null)
            {
                error = $"Unsupported keyboard key '{piece}'.";
                return false;
            }

            if (parsed.Contains(canonical, StringComparer.Ordinal))
            {
                error = "A key is repeated in the chord.";
                return false;
            }

            parsed.Add(canonical);
        }

        var modifiers = parsed.Where(Modifiers.Contains).ToArray();
        var ordinary = parsed.Where(key => !Modifiers.Contains(key)).ToArray();
        if (ordinary.Length != 1)
        {
            error = "A keyboard chord must contain exactly one ordinary key and may include modifiers.";
            return false;
        }

        keys = [.. modifiers, .. ordinary];
        return true;
    }

    public static bool IsRisky(IReadOnlyList<string> keys)
    {
        var actual = new HashSet<string>(keys, StringComparer.Ordinal);
        return RiskyCombos.Any(risky => risky.SetEquals(actual));
    }
}
