using System.Text.RegularExpressions;

namespace Artas.Core.Routing;

public sealed record CommandPrompt(string Prefix, string Question, string ExpectedTool);

/// <summary>Interpret only short requests directed at the assistant. Never treat quoted text as commands.</summary>
public static partial class AssistantDialogue
{
    [GeneratedRegex(@"^(?:(?:эй|окей)[ ,]+)?(?:артас|artas|джарвис|jarvis)[\s,.:!—-]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 80)]
    private static partial Regex WakeWord();

    [GeneratedRegex(@"^(?:не мог бы ты|не могла бы ты|можешь(?: ли ты)?|можно тебя попросить|прошу тебя|будь добр|будь добра|давай)[ ,]+(?:пожалуйста[ ,]+)?(?:мне[ ,]+)?(?<verb>создать|сделать|открыть|найти|запустить|перевести|проанализировать|показать|рассказать|создай|сделай|открой|найди|запусти|переведи|проанализируй|покажи)(?<target>\s+.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 80)]
    private static partial Regex Request();

    [GeneratedRegex(@"^(?:найди|поищи)\s+(?:мне\s+)?(?:все\s+)?(?:файлы|документы)\s+(?:(?:с названием|по имени|по названию|под названием)\s+)?(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 80)]
    private static partial Regex PluralSearch();

    [GeneratedRegex(@"^(?:сделай|создай|подготовь)\s+(?:мне\s+)?(?:презентацию|презу)(?:\s+на\s+(\d{1,2})\s+слайд(?:а|ов)?)?(?:\s+(?:на тему|про|о))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 80)]
    private static partial Regex Deck();

    public static string Normalize(string input)
    {
        if (input.Length > 500) return input;
        var text = WakeWord().Replace(input.Trim(), "");
        var match = Request().Match(text);
        if (match.Success)
        {
            var verb = match.Groups["verb"].Value.ToLowerInvariant() switch
            {
                "создать" => "создай",
                "сделать" => "сделай",
                "открыть" => "открой",
                "найти" => "найди",
                "запустить" => "запусти",
                "перевести" => "переведи",
                "проанализировать" => "проанализируй",
                "показать" => "покажи",
                "рассказать" => "расскажи",
                var v => v
            };
            var target = match.Groups["target"].Value;
            text = verb + (target.Contains(" с текстом ", StringComparison.OrdinalIgnoreCase) ? target : target.TrimEnd('?'));
        }
        var plural = PluralSearch().Match(text);
        if (plural.Success) text = "найди файл " + plural.Groups[1].Value;
        return text;
    }

    public static CommandPrompt? MissingArgument(string input)
    {
        var key = Normalize(input).ToLowerInvariant().TrimEnd(' ', '.', '!', '?', ',');
        if (key.StartsWith("пожалуйста", StringComparison.Ordinal)) key = key["пожалуйста".Length..].TrimStart(' ', ',');
        var deck = Deck().Match(key);
        if (deck.Success)
        {
            var pages = deck.Groups[1].Success ? " на " + deck.Groups[1].Value + " слайдов" : "";
            return new("создай презентацию" + pages + " на тему ", "Сэр, о чём сделать презентацию?", "compile_research_report");
        }
        return key switch
        {
            "найди файл" or "поищи файл" or "найди документ" or "найди файлы" =>
                new("найди файл ", "Сэр, как называется файл? Можно назвать часть имени.", "search_files"),
            "найди папку" or "поищи папку" => new("найди папку ", "Сэр, какую папку искать?", "search_folders"),
            "запусти" or "запусти программу" or "запусти приложение" or "открой приложение" or "запусти игру" =>
                new("запусти ", "Сэр, что запустить?", "launch_app"),
            "создай папку" or "сделай папку" or "создай новую папку" =>
                new("создай папку ", "Сэр, как назвать папку?", "create_folder"),
            "создай файл" or "сделай файл" or "создай текстовый файл" =>
                new("создай файл ", "Сэр, как назвать файл? Можно сразу добавить «с текстом» и продиктовать содержимое.", "create_file"),
            _ => null
        };
    }

    public static bool WantsHelp(string input) =>
        Normalize(input).ToLowerInvariant().TrimEnd(' ', '.', '!', '?') is
            "что ты умеешь" or "что ты можешь" or "чем ты можешь помочь" or "покажи возможности" or "какие есть команды" or "список команд";

    public static string? Complete(CommandPrompt prompt, string reply)
    {
        var text = reply.Trim();
        var body = prompt.ExpectedTool == "create_file"
            ? text.IndexOf(" с текстом ", StringComparison.OrdinalIgnoreCase)
            : -1;
        var argument = body < 0 ? text : text[..body];
        if (text.Length is 0 or > 320 || argument.Contains('?') || text.Any(char.IsControl) ||
            Regex.IsMatch(text, @"^(?:не|нет|отмена|отмени|отставить|подожди|хватит|стоп|передумал|забудь|что|как|почему|где|зачем|кто|когда|сколько|расскажи|объясни|напомни|привет|приветствую|спасибо|вместо|удали|выключи|включи|закрой|сделай|открой|запусти|создай|покажи|найди)(?:\s|[,.!]|$)", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(80)) ||
            text.StartsWith('/') || text.Contains("://", StringComparison.Ordinal) ||
            text.ToLowerInvariant() is "нет" or "да" or "спасибо" or "привет" or "хорошо" or "не надо" ||
            DeterministicRouter.Match(text) is { Count: > 0 } || WantsHelp(text) || MissingArgument(text) is not null)
            return null;
        if (prompt.ExpectedTool == "compile_research_report")
            text = Regex.Replace(text, @"^(?:на тему|про|о|об)\s+", "", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(80));
        else if (prompt.ExpectedTool is "create_file" or "create_folder")
            text = Regex.Replace(text, @"^(?:назови(?: её| его)?|с названием|пусть будет)\s+", "", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(80));
        var assembled = prompt.Prefix + text;
        var intents = DeterministicRouter.Match(assembled);
        return intents is { Count: 1 } && intents[0].Tool == prompt.ExpectedTool ? assembled : null;
    }
}
