using System.Text.RegularExpressions;

namespace Artas.Core.Routing;

public static partial class ObjectiveShape
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(80);

    public static bool IsComplexObjective(string? text)
    {
        var t = (text ?? string.Empty).Trim().ToLowerInvariant();
        if (t.Length == 0 || t.Length < 24)
        {
            return CreativeArtifactRegex().IsMatch(t) && t.Length != 0;
        }

        var sequence = DeterministicRouter.SplitSequence(t).Count > 1 || SequenceRegex().IsMatch(t);
        var outcome = OutcomeRegex().IsMatch(t);
        var manyWords = WordRegex().Count(t) >= 18;
        var actionCount = ActionRegex().Count(t);
        var creativeArtifact = CreativeArtifactRegex().IsMatch(t);
        return (sequence && actionCount >= 2) || outcome || creativeArtifact || (manyWords && actionCount >= 2) || actionCount >= 3;
    }

    public static bool IsActionableObjective(string? text)
    {
        var normalized = string.Join(' ', (text ?? string.Empty).Trim().ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (normalized.Length is 0 or > 500 || InformationalObjectiveRegex().IsMatch(normalized))
        {
            return false;
        }

        return InitialActionObjectiveRegex().IsMatch(normalized);
    }

    [GeneratedRegex("""\b(?:сначала|затем|потом|после\s+этого)\b""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 80)]
    private static partial Regex SequenceRegex();

    [GeneratedRegex("""\b(?:организуй|подготовь|исследуй|проанализируй|автоматизируй|собери|разберись|составь|реализуй|почини|оптимизируй)\b""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 80)]
    private static partial Regex OutcomeRegex();

    [GeneratedRegex("""\w+""", RegexOptions.CultureInvariant, 80)]
    private static partial Regex WordRegex();

    [GeneratedRegex("""\b(?:открой|запусти|создай|сделай|найди|напиши|сохрани|отправь|проверь|проанализируй|подготовь|удали)\b""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 80)]
    private static partial Regex ActionRegex();

    [GeneratedRegex("""\b(?:сделай|создай|разработай|сверстай|реализуй)\b[^.!?]{0,100}\b(?:сайт|лендинг|веб[-\s]?страниц|презентаци|приложени|проект|игру|магазин)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 80)]
    private static partial Regex CreativeArtifactRegex();

    [GeneratedRegex("""^(?:как|что|чем|почему|зачем|когда|где|сколько|можешь\s+ли|можешь\s+рассказать|расскажи|объясни|опиши|перечисли|покажи\s+как|напиши\s+как)\b""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 80)]
    private static partial Regex InformationalObjectiveRegex();

    [GeneratedRegex("""^(?:пожалуйста\s+)?(?:ну\s+)?(?:а\s+)?(?:открой|открыть|запусти|запустить|включи|включить|создай|создать|создаю|сознаю|сделай|сделать|найди|найти|поищи|поставь|установи|удали|удалить|покажи|прочитай|скопируй|перемести|переименуй|нажми|кликни|введи|сохрани|обнови|проверь|закрой|сверни|разверни|подготовь|сформируй|составь)\b""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 80)]
    private static partial Regex InitialActionObjectiveRegex();
}
