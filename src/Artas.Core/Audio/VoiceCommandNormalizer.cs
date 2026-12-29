using System.Text.RegularExpressions;

namespace Artas.Core.Audio;

public static partial class VoiceCommandNormalizer
{
    private static readonly char[] TokenPunctuation = ['.', '!', '?', ',', '…'];
    private static readonly char[] RouterBreakingTerminalPunctuation = ['!', '?', '…'];

    public static string Normalize(string text)
    {
        var normalized = (text ?? string.Empty).Trim();
        if (normalized.Length == 0)
        {
            return string.Empty;
        }

        normalized = AssistantAddress().Replace(normalized, string.Empty);
        if (normalized.StartsWith("пожалуйста", StringComparison.OrdinalIgnoreCase)
            && (normalized.Length == "пожалуйста".Length || char.IsWhiteSpace(normalized["пожалуйста".Length]) || TokenPunctuation.Contains(normalized["пожалуйста".Length])))
        {
            var remainder = normalized["пожалуйста".Length..].TrimStart().TrimStart(TokenPunctuation).TrimStart();
            if (remainder.Length != 0)
            {
                normalized = remainder;
            }
        }

        if (normalized.Length == 0)
        {
            return string.Empty;
        }

        // Resolve polite requests before matching a complete game name, never inside dictated content.
        normalized = Routing.AssistantDialogue.Normalize(normalized);
        if (SplitGameRequest().IsMatch(normalized)) return "запусти Terraria";
        normalized = NormalizeAsrCommandConfusions(normalized);

        var firstEnd = 0;
        while (firstEnd < normalized.Length && !char.IsWhiteSpace(normalized[firstEnd]))
        {
            firstEnd++;
        }

        var firstToken = normalized[..firstEnd].Trim(TokenPunctuation);
        var firstCanonical = CanonicalCommandVerb(firstToken);
        if (firstCanonical is null)
        {
            return normalized;
        }

        var freeFormIndex = normalized.IndexOf(" с текстом ", StringComparison.OrdinalIgnoreCase);
        var commandPrefixEnd = freeFormIndex >= 0 ? freeFormIndex : normalized.Length;
        var commandPrefix = ClauseCommandTokenPattern().Replace(normalized[..commandPrefixEnd], static match =>
        {
            var canonical = CanonicalCommandVerb(match.Groups["verb"].Value);
            return canonical is null ? match.Value : match.Groups["prefix"].Value + canonical;
        });
        var command = commandPrefix + normalized[commandPrefixEnd..];
        command = NormalizeFolderCommandPunctuation(command);
        if (firstCanonical is "запусти" or "открой" or "включи")
        {
            var target = GameRequest().Match(command);
            if (target.Success) return firstCanonical + " Terraria";
        }
        return StripsRouterBreakingTerminalPunctuation(firstCanonical) && freeFormIndex < 0
            ? command.TrimEnd(RouterBreakingTerminalPunctuation).TrimEnd()
            : command;
    }

    [GeneratedRegex(@"^(?:(?:эй|окей)[, ]+)?(?:артас|artas|джарвис|jarvis)[\s,.:!—-]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 80)]
    private static partial Regex AssistantAddress();

    // Whisper sometimes attaches the unstressed first syllable to the imperative.
    [GeneratedRegex(@"^запустите\s+р{1,2}[ао]ри[юя][\s.!?…]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 80)]
    private static partial Regex SplitGameRequest();

    // Limit ASR correction to a complete app-launch clause. Preserve literal text and file names.
    [GeneratedRegex(@"^\S+\s+(?:(?:мне|пожалуйста|игру|приложение)\s+){0,3}(?:т[еи]р{1,2}[ао]ри[яюи]|terraria)(?:,?\s+пожалуйста)?[\s.!?…]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 80)]
    private static partial Regex GameRequest();

    private static string NormalizeAsrCommandConfusions(string value)
    {
        var freeFormIndex = value.IndexOf(" с текстом ", StringComparison.OrdinalIgnoreCase);
        var commandPrefixEnd = freeFormIndex >= 0 ? freeFormIndex : value.Length;
        var commandPrefix = MisheardDesktopLocationPattern().Replace(value[..commandPrefixEnd], "на рабочем столе");
        commandPrefix = CommaBeforeDesktopLocationPattern().Replace(commandPrefix, " ");
        return commandPrefix + value[commandPrefixEnd..];
    }

    private static string NormalizeFolderCommandPunctuation(string value) =>
        FolderCommandCommaPattern().Replace(value, "${prefix} ");

    [GeneratedRegex("""(?<prefix>^|[,;]\s+(?:(?:и\s+)?(?:потом|затем)\s+)?|\sи\s+(?:(?:потом|затем)\s+)?|\s(?:потом|затем)\s+)(?<verb>\p{L}+)(?=\s|$|[.!?…,;])""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 80)]
    private static partial Regex ClauseCommandTokenPattern();

    [GeneratedRegex("""\b(?:на\s+)?(?:работе\s+встали|рабочими\s+стали|рабочем\s+стали|рабочий\s+стали)\b""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 80)]
    private static partial Regex MisheardDesktopLocationPattern();

    [GeneratedRegex("""\s*,\s*(?=на\s+рабочем\s+столе\b)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 80)]
    private static partial Regex CommaBeforeDesktopLocationPattern();

    [GeneratedRegex("""^(?<prefix>(?:создай|сделай)\s+(?:новую\s+)?папку)\s*,\s*""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 80)]
    private static partial Regex FolderCommandCommaPattern();

    private static bool StripsRouterBreakingTerminalPunctuation(string canonical) => canonical is
        "открой" or "запусти" or "включи" or "создай" or "сделай" or "найди" or "поставь" or "установи"
        or "удали" or "покажи" or "прочитай" or "скопируй" or "перемести" or "переименуй" or "нажми"
        or "закрой" or "проверь" or "сохрани" or "подготовь" or "сравни";

    private static string? CanonicalCommandVerb(string token) => token.ToLowerInvariant() switch
    {
        "открой" or "открою" or "откройте" or "открыть" => "открой",
        "запусти" or "запущу" or "запустите" or "запустить" => "запусти",
        "включи" or "включу" or "включить" => "включи",
        "создай" or "создам" or "создаю" or "сознаю" or "создать" => "создай",
        "сделай" or "сделаю" or "сделаем" or "делай" or "делаю" or "сделать" => "сделай",
        "найди" or "найду" or "поищи" or "ищи" or "найти" => "найди",
        "поставь" or "поставлю" or "поставить" => "поставь",
        "установи" or "установлю" or "установить" => "установи",
        "удали" or "удалю" or "удалить" => "удали",
        "покажи" or "покажу" or "показать" => "покажи",
        "прочитай" or "прочитаю" or "прочитать" => "прочитай",
        "скопируй" or "скопирую" or "скопировать" => "скопируй",
        "перемести" or "перемещу" or "переместить" or "перенеси" or "перенесу" or "перенести" => "перемести",
        "переименуй" or "переименую" or "переименовать" => "переименуй",
        "нажми" or "нажму" or "нажать" or "кликни" or "кликну" or "кликнуть" => "нажми",
        "закрой" or "закрою" or "закрыть" => "закрой",
        "скажи" or "скажу" or "сказать" or "озвучь" or "озвучу" or "озвучить" => "скажи",
        "проверь" or "проверю" or "проверить" => "проверь",
        "сохрани" or "сохраню" or "сохранить" => "сохрани",
        "отправь" or "отправлю" or "отправить" => "отправь",
        "напиши" or "напишу" or "написать" => "напиши",
        "подготовь" or "подготовлю" or "подготовить" => "подготовь",
        "замени" or "замените" or "заменить" => "замени",
        "измени" or "измените" or "изменить" => "измени",
        "поменяй" or "поменяйте" or "поменять" => "поменяй",
        "переведи" or "перевести" or "переведите" => "переведи",
        "проанализируй" or "проанализируйте" => "проанализируй",
        "сравни" or "сравню" or "сравнить" => "сравни",
        _ => null,
    };
}
