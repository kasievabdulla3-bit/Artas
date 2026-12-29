using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Artas.Core.Routing;

public static partial class DeterministicRouter
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(150);
    private static readonly ConcurrentDictionary<string, Regex> RegexCache = new(StringComparer.Ordinal);
    private static readonly char[] ArgumentTrimChars = [' ', '.', ',', '"'];
    private static readonly char[] UrlTrimChars = ['<', '>', '(', ')', '[', ']', '{', '}', '«', '»', '"', '\''];

    public static IReadOnlyList<FastIntent>? Match(string? text)
    {
        var normalized = NormalizePoliteImperative(AssistantDialogue.Normalize(text ?? string.Empty));
        normalized = RegexFor("""\s+и\s+(?=сохрани(?:те)?(?:\s+(?:файл|её|ее|его))?\s+(?:на|в)\s+)""").Replace(normalized, " ");
        normalized = RegexFor("""\s*,\s*(?=сохрани(?:те)?(?:\s+(?:файл|её|ее|его))?\s+(?:на|в)\s+)""").Replace(normalized, " ");
        var researchPresentation = RxMatch(normalized, """^(?:проведи\s+исследование|исследуй|изучи|проанализируй)(?:\s+тему)?\s+(.+?)\s+и\s+(?:подготовь|создай|сделай)\s+(?:powerpoint\s+)?презентацию\s+(.+?)$""");
        if (researchPresentation.Success)
        {
            normalized = "сделай презентацию про " + researchPresentation.Groups[1].Value.Trim() + " " + researchPresentation.Groups[2].Value.Trim();
        }
        if (normalized.Length == 0 || normalized.Length > 500)
        {
            return null;
        }

        var compoundResearchReport = MatchCompoundResearchReportSequence(normalized);
        if (compoundResearchReport is not null)
        {
            return [compoundResearchReport];
        }

        var contextualFileSequence = MatchContextualFileSequence(normalized);
        if (contextualFileSequence is not null)
        {
            return contextualFileSequence;
        }

        var contextualWindowInputSequence = MatchContextualWindowInputSequence(normalized);
        if (contextualWindowInputSequence is not null)
        {
            return contextualWindowInputSequence;
        }

        if (normalized.StartsWith("управляй", StringComparison.OrdinalIgnoreCase))
        {
            var directScreenIntent = MatchSystemAndInformation(normalized, normalized.ToLowerInvariant().Trim(' ', '.'));
            if (directScreenIntent?.Tool == "operate_screen")
            {
                return [directScreenIntent];
            }
        }

        var parts = SplitSequence(normalized);
        if (parts.Count == 0)
        {
            return null;
        }

        var intents = new List<FastIntent>(parts.Count);
        foreach (var part in parts)
        {
            var trimmedPart = part.Trim();
            var intent = MatchOne(trimmedPart);
            if (intent is null
                && intents.Count != 0
                && intents[^1].Tool.StartsWith("create_", StringComparison.Ordinal)
                && RxIsMatch(trimmedPart, """^(?:файл|документ|таблицу|презентацию|папку)\s+"""))
            {
                intent = MatchOne("создай " + trimmedPart);
            }

            if (intent is null)
            {
                return null;
            }

            intents.Add(intent);
        }

        return intents.Count == 0 ? null : intents;
    }

    private static string NormalizePoliteImperative(string value)
    {
        var normalized = RegexFor("""^(?:пожалуйста[,]?\s+)?(?:сначала|сперва)\s+""").Replace(RegexFor("""^пожалуйста[,]?\s+""").Replace(value.Trim(), string.Empty).Trim(), string.Empty).Trim();
        if (!normalized.Contains(" с текстом ", StringComparison.OrdinalIgnoreCase) && !normalized.Contains('"') && !normalized.Contains('«'))
        {
            normalized = normalized.TrimEnd('.', '!').Trim();
        }
        normalized = RegexFor("""\s+пожалуйста$""").Replace(normalized, string.Empty).Trim();
        normalized = RegexFor("""\b([a-zа-я0-9-]+)\s+точка\s+(ком|com|ру|ru|net|org|txt|exe)\b""").Replace(normalized, static match =>
        {
            var suffix = match.Groups[2].Value.ToLowerInvariant() switch
            {
                "ком" => "com",
                "ру" => "ru",
                var value => value,
            };
            var host = match.Groups[1].Value.ToLowerInvariant() switch
            {
                "ютуб" => "youtube",
                "гугл" => "google",
                "вк" => "vk",
                var value => value,
            };
            return host + "." + suffix;
        });
        normalized = RegexFor("""^((?:создай|сделай|открой|запусти|закрой|удали|найди|покажи|прочитай|скопируй|перемести|включи|выключи))-ка\s+""").Replace(normalized, "$1 ");
        normalized = RegexFor("""^((?:создай|сделай|открой|запусти|закрой|удали|найди|покажи|прочитай|скопируй|перемести|включи|выключи))\s+пожалуйста\s+""").Replace(normalized, "$1 ");
        normalized = RegexFor("""^((?:создай|сделай|открой|запусти|закрой|удали|найди|покажи|прочитай|скопируй|перемести|включи|выключи))\s+мне\s+""").Replace(normalized, "$1 ");
        var future = RxMatch(normalized, """^(?:я\s+)?(создам|сделаю|открою|запущу|закрою|удалю|найду|покажу|прочитаю|скопирую|перемещу|включу|выключу)\s+(.+)$""");
        if (future.Success)
        {
            normalized = future.Groups[1].Value.ToLowerInvariant() switch
            {
                "создам" => "создай",
                "сделаю" => "сделай",
                "открою" => "открой",
                "запущу" => "запусти",
                "закрою" => "закрой",
                "удалю" => "удали",
                "найду" => "найди",
                "покажу" => "покажи",
                "прочитаю" => "прочитай",
                "скопирую" => "скопируй",
                "перемещу" => "перемести",
                "включу" => "включи",
                _ => "выключи",
            } + " " + future.Groups[2].Value;
        }

        var collective = RxMatch(normalized, """^давай\s+(создадим|сделаем|откроем|запустим|закроем|удалим|найд[её]м|покажем|прочитаем|скопируем|переместим|включим|выключим)\s+(.+)$""");
        if (collective.Success)
        {
            normalized = collective.Groups[1].Value.ToLowerInvariant() switch
            {
                "создадим" => "создай",
                "сделаем" => "сделай",
                "откроем" => "открой",
                "запустим" => "запусти",
                "закроем" => "закрой",
                "удалим" => "удали",
                "найдём" or "найдем" => "найди",
                "покажем" => "покажи",
                "прочитаем" => "прочитай",
                "скопируем" => "скопируй",
                "переместим" => "перемести",
                "включим" => "включи",
                _ => "выключи",
            } + " " + collective.Groups[2].Value;
        }

        var desired = RxMatch(normalized, """^я\s+хочу\s+(презентацию|powerpoint|папку|файл|документ|таблицу)\s+(.+)$""");
        if (desired.Success)
        {
            normalized = "сделай " + desired.Groups[1].Value + " " + desired.Groups[2].Value;
        }

        var infinitive = RxMatch(normalized, """^(?:(?:мне\s+)?(?:нужно|надо)|можешь)\s+(создать|сделать|открыть|запустить|закрыть|удалить|найти|показать|прочитать|скопировать|переместить|включить|выключить)\s+(.+)$""");
        if (infinitive.Success)
        {
            var imperative = infinitive.Groups[1].Value.ToLowerInvariant() switch
            {
                "создать" => "создай",
                "сделать" => "сделай",
                "открыть" => "открой",
                "запустить" => "запусти",
                "закрыть" => "закрой",
                "удалить" => "удали",
                "найти" => "найди",
                "показать" => "покажи",
                "прочитать" => "прочитай",
                "скопировать" => "скопируй",
                "переместить" => "перемести",
                "включить" => "включи",
                _ => "выключи",
            };
            normalized = imperative + " " + infinitive.Groups[2].Value;
        }

        return normalized;
    }

    public static IReadOnlyList<string> SplitSequence(string? text)
    {
        const string pattern = """\s+(?:затем|потом|после\s+этого)\s+|\s+и\s+(?=(?:открой|запусти|выполни|включи|подожди|жди|создай|найди|поищи|поставь|установи|сделай|удали|обнови|прочитай|проинспектируй|покажи|скопируй|замени|отредактируй|узнай|скажи|озвучь|вызови|проверь|получи|запомни|забудь|перемести|перенеси|переименуй|допиши|напечатай|введи|вставь|нажми|кликни|закрой|переключись|активируй|закрепи|сверни|разверни|восстанови|организуй|разбери|наведи|архивируй|сожми|распакуй|извлеки|разархивируй|проанализируй|объясни|расскажи|суммируй|выдели|переведи|оцени|сохрани|отправь|напиши|составь|подготовь|сравни))|[;,]\s+(?=(?:открой|запусти|выполни|включи|подожди|жди|создай|найди|поищи|поставь|установи|сделай|удали|обнови|прочитай|проинспектируй|покажи|скопируй|замени|отредактируй|узнай|скажи|озвучь|вызови|проверь|получи|запомни|забудь|перемести|перенеси|переименуй|допиши|напечатай|введи|вставь|нажми|кликни|закрой|переключись|активируй|закрепи|сверни|разверни|восстанови|организуй|разбери|наведи|архивируй|сожми|распакуй|извлеки|разархивируй|проанализируй|объясни|расскажи|суммируй|выдели|переведи|оцени|сохрани|отправь|напиши|составь|подготовь|сравни))""";
        var source = text ?? string.Empty;
        var masked = MaskQuotedText(source);
        var matches = RegexFor(pattern).Matches(masked);
        if (matches.Count == 0)
        {
            var single = source.Trim();
            return single.Length == 0 ? [] : [single];
        }

        var parts = new List<string>(matches.Count + 1);
        var start = 0;
        foreach (Match match in matches)
        {
            var current = source[start..match.Index];
            if (IsShellCommandStart(current))
            {
                break;
            }

            AddSequencePart(parts, current);
            start = match.Index + match.Length;
        }

        AddSequencePart(parts, source[start..]);
        return parts;
    }

    private static bool IsShellCommandStart(string text) =>
        RegexFor("""^\s*(?:выполни|запусти)\s+(?:в\s+(?:powershell|pwsh|cmd)\s+)?(?:команду|терминальную\s+команду)\s+""").IsMatch(text);

    private static bool IsQuoteOpeningBoundary(string source, int index)
    {
        if (index == 0)
        {
            return true;
        }

        var previous = source[index - 1];
        return char.IsWhiteSpace(previous) || previous is '(' or '[' or '{' or ':' or '=' or '—' or '–' or '-';
    }

    private static void AddSequencePart(List<string> parts, string part)
    {
        var trimmed = part.Trim();
        if (trimmed.Length != 0)
        {
            parts.Add(trimmed);
        }
    }

    private static string MaskQuotedText(string source)
    {
        var chars = source.ToCharArray();
        char? closingQuote = null;
        for (var index = 0; index < chars.Length; index++)
        {
            var current = chars[index];
            if (closingQuote is null)
            {
                var possibleClosingQuote = current switch
                {
                    '"' or '\'' or '“' or '‘' or '«' => current switch
                    {
                        '“' => '”',
                        '‘' => '’',
                        '«' => '»',
                        _ => current,
                    },
                    _ => (char?)null,
                };
                if (possibleClosingQuote is not null && IsQuoteOpeningBoundary(source, index))
                {
                    closingQuote = possibleClosingQuote;
                    chars[index] = 'x';
                }

                continue;
            }

            chars[index] = 'x';
            if (current == closingQuote)
            {
                closingQuote = null;
            }
        }

        return new string(chars);
    }

    private static FastIntent? MatchOne(string text)
    {
        var t = text.Trim();
        var low = t.ToLowerInvariant().Trim(' ', '.');

        return MatchSystemAndInformation(t, low)
            ?? MatchLaunchAndOpenFastPath(t, low)
            ?? MatchWebAndResearch(t, low)
            ?? MatchFilesAndDocuments(t, low)
            ?? MatchWindowsAndApplications(t, low);
    }

    private static FastIntent Intent(string tool, IReadOnlyDictionary<string, object?> args, double confidence = .96) =>
        new(tool, args, confidence);

    private static Regex RegexFor(string pattern) =>
        RegexCache.GetOrAdd(pattern, static p => new Regex(p, Options, RegexTimeout));

    private static Match RxMatch(string input, string pattern) => RegexFor(pattern).Match(input);

    private static bool RxIsMatch(string input, string pattern) => RegexFor(pattern).IsMatch(input);

    private static bool RxFullMatch(string input, string pattern) =>
        RegexFor("""\A(?:""" + pattern + """)\z""").IsMatch(input);

    private static string CleanArg(string? value) => (value ?? string.Empty).Trim().Trim(ArgumentTrimChars);

    private static bool IsUnresolvedPathPronoun(string value)
    {
        var normalized = value.Trim().Trim('.', '!').ToLowerInvariant();
        return normalized is "его" or "её" or "ее" or "их" or "этот файл" or "эту папку" or "найденный файл" or "найденную папку" or "туда" or "в него" or "в неё" or "в нее";
    }

    private static bool SafeName(string? value)
    {
        var v = (value ?? string.Empty).Trim();
        return v.Length != 0 && v.Length <= 240 && v.All(c => !char.IsControl(c));
    }

    private static (string Name, string Folder) SplitLocation(string? value)
    {
        var v = CleanArg(value);
        (string Pattern, string Folder)[] patterns =
        [
            ("""(?:^|\s+)на\s+(?:мо[её]м\s+)?рабочем\s+столе$""", "desktop"),
            ("""(?:^|\s+)на\s+столе$""", "desktop"),
            ("""(?:^|\s+)на\s+десктопе$""", "desktop"),
            ("""(?:^|\s+)в\s+(?:моих\s+)?документах$""", "documents"),
            ("""(?:^|\s+)в\s+(?:моих\s+)?загрузках$""", "downloads"),
            ("""(?:^|\s+)в\s+(?:моих\s+)?картинках$""", "pictures"),
            ("""(?:^|\s+)в\s+(?:мо[её]м\s+)?видео$""", "videos"),
            ("""(?:^|\s+)в\s+(?:моей\s+)?музыке$""", "music"),
        ];
        foreach (var (pattern, folder) in patterns)
        {
            if (RxIsMatch(v, pattern))
            {
                return (CleanArg(RegexFor(pattern).Replace(v, string.Empty)), folder);
            }
        }

        var driveLocation = RxMatch(v, """^(.*?)\s+на\s+диске\s+([A-Za-z])[:]?$""");
        if (driveLocation.Success)
        {
            return (CleanArg(driveLocation.Groups[1].Value), driveLocation.Groups[2].Value.ToUpperInvariant() + ":");
        }

        return (v, string.Empty);
    }

    private static string CleanFolder(string? value)
    {
        var v = CleanDestination(value);
        return v.ToLowerInvariant() switch
        {
            "загрузки" or "загрузках" => "загрузки",
            "документы" or "документах" => "документы",
            "рабочий стол" or "рабочем столе" => "рабочий стол",
            "картинки" or "картинках" => "картинки",
            "видео" => "видео",
            "музыка" or "музыке" => "музыка",
            "изображения" or "изображениях" => "картинки",
            "проект" or "проекте" or "текущий проект" or "текущем проекте" or "project" => ".",
            _ => v,
        };
    }

    private static string CleanDestination(string? value)
    {
        var v = CleanArg(value);
        return CleanArg(RegexFor("""^(?:папку|папка|каталог|директорию|файл)\s+""").Replace(v, string.Empty));
    }

    private static (string Source, string Destination) SplitSourceDestination(string? value)
    {
        var v = CleanArg(value);
        var lower = v.ToLowerInvariant();
        var bestIndex = -1;
        var bestLength = 0;
        foreach (var separator in new[] { " в ", " на " })
        {
            var index = lower.LastIndexOf(separator, StringComparison.Ordinal);
            if (index > bestIndex)
            {
                bestIndex = index;
                bestLength = separator.Length;
            }
        }

        if (bestIndex <= 0)
        {
            return (string.Empty, string.Empty);
        }

        return (CleanArg(v[..bestIndex]), CleanArg(v[(bestIndex + bestLength)..]));
    }

    private static string LocatedMoveSource(string original)
    {
        var value = CleanArg(original);
        (string Pattern, string Folder)[] knownLocations =
        [
            ("""\s+(?:с|со)\s+рабочего\s+стола$""", "рабочий стол"),
            ("""\s+(?:с|со)\s+стола$""", "рабочий стол"),
            ("""\s+(?:с|со)\s+десктопа$""", "рабочий стол"),
            ("""\s+из\s+загрузок$""", "загрузки"),
            ("""\s+из\s+документов$""", "документы"),
            ("""\s+из\s+картинок$""", "картинки"),
            ("""\s+из\s+папки\s+загрузки$""", "загрузки"),
            ("""\s+из\s+папки\s+документы$""", "документы"),
        ];
        foreach (var (pattern, folder) in knownLocations)
        {
            var match = RxMatch(value, pattern);
            if (match.Success)
            {
                var name = CleanArg(value[..match.Index]);
                return SanitizeRelativeWindowsPath(name.Length == 0 ? value : folder + "/" + name);
            }
        }

        var customFolder = RxMatch(value, """\s+из\s+папки\s+(.+?)$""");
        if (customFolder.Success)
        {
            var name = CleanArg(value[..customFolder.Index]);
            var folder = SanitizeRelativeWindowsPath(CleanArg(customFolder.Groups[1].Value));
            if (name.Length != 0 && folder.Length != 0)
            {
                return SanitizeRelativeWindowsPath(folder + "/" + name);
            }
        }

        return value;
    }

    private static string LocatedExistingPath(string original)
    {
        var moved = LocatedMoveSource(original);
        return !string.Equals(moved, CleanArg(original), StringComparison.Ordinal) ? moved : LocatedPath(original);
    }

    private static string LocatedPath(string? original)
    {
        var (name, folder) = SplitLocation(original);
        return SanitizeRelativeWindowsPath(folder.Length == 0 || name.Length == 0 ? name : FolderAlias(folder) + "/" + name);
    }

    private static string LocatedName(string? original, string fallback)
    {
        // Preserve parent segments for path validation. Removing their dots can retarget a write.
        var raw = original?.Trim().Trim('"', '«', '»');
        if (raw is not null && raw.Split('/', '\\').Contains("..", StringComparer.Ordinal))
        {
            return raw;
        }
        var (clean, folder) = SplitLocation(original);
        var name = clean.Length == 0 ? fallback : clean;
        return SanitizeRelativeWindowsPath(folder.Length == 0 ? name : FolderAlias(folder) + "/" + name);
    }

    private static string PresentationFileStem(string topic)
    {
        var fileTopic = RegexFor("""[<>:"/\\|?*\x00-\x1f]+""").Replace(topic, " ");
        fileTopic = string.Join(' ', fileTopic.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim(' ', '.');
        if (fileTopic.Length == 0)
        {
            fileTopic = "тема";
        }

        return fileTopic[..Math.Min(48, fileTopic.Length)].TrimEnd(' ', '.');
    }

    private static string SanitizeRelativeWindowsPath(string path)
    {
        if (path.Length == 0 || path.StartsWith('/') || RegexFor("""^[A-Za-z]:[\\/]""").IsMatch(path))
        {
            return path;
        }

        var segments = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index < segments.Length; index++)
        {
            var cleaned = RegexFor("""[<>:"|?*\x00-\x1f]+""").Replace(segments[index], " ");
            cleaned = string.Join(' ', cleaned.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim(' ', '.');
            segments[index] = cleaned.Length == 0 ? "без имени" : cleaned;
        }

        return string.Join('/', segments);
    }

    private static string FolderAlias(string folder) => folder switch
    {
        "desktop" => "рабочий стол",
        "documents" => "документы",
        "downloads" => "загрузки",
        "pictures" => "картинки",
        "videos" => "видео",
        "music" => "музыка",
        _ => folder,
    };

    private static bool PathHasExtension(string path)
    {
        var name = BaseName(path);
        var dot = name.LastIndexOf('.');
        return dot > 0 && dot < name.Length - 1;
    }

    private static string BaseName(string path) =>
        path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? string.Empty;
}
