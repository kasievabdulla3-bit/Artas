namespace Artas.Core.Routing;

public static partial class DeterministicRouter
{
    private static FastIntent? MatchCompoundResearchReportSequence(string normalized)
    {
        var match = RxMatch(normalized, """^(?:исследуй|изучи|проанализируй)(?:\s+тему)?\s+(.+?)\s+и\s+(?:сохрани|создай|подготовь|сделай)\s+(?:краткий\s+|короткий\s+)?(?:аналитический\s+)?отч[её]т\s+в\s+(?:(?:файл|документ)\s+)?(.+?)[.!]?$""");
        if (!match.Success)
        {
            return null;
        }

        var topic = NormalizeSingleWordRussianTopic(match.Groups[1].Value.Trim());
        var target = CleanArg(match.Groups[2].Value);
        if (topic.Length < 3 || target.Length == 0)
        {
            return null;
        }

        if (!BaseName(target).Contains('.'))
        {
            target += ".docx";
        }

        return Intent("compile_research_report", new Dictionary<string, object?> { ["topic"] = topic, ["path"] = target }, .95);
    }

    private static FastIntent? MatchWebAndResearch(string t, string low)
    {
        static string CleanEmailPart(string value)
        {
            var cleaned = value.Trim();
            return cleaned.Length >= 2
                && ((cleaned[0] == '"' && cleaned[^1] == '"') || (cleaned[0] == '«' && cleaned[^1] == '»'))
                    ? cleaned[1..^1].Trim()
                    : cleaned;
        }

        var match = RxMatch(t, """^(?:напиши|составь|подготовь)(?:\s+черновик)?\s+письмо\s+(?:для|к)\s+([^\s]+@[^\s]+)(?:\s+(?:тема|с\s+темой)\s+(.+?))?\s+(?:текст|с\s+текстом)\s+(.+)$""");
        if (match.Success)
        {
            var recipient = match.Groups[1].Value.Trim();
            var subject = CleanEmailPart(match.Groups[2].Value);
            var body = CleanEmailPart(match.Groups[3].Value);
            if (recipient.Length != 0 && body.Length != 0)
            {
                return Intent("compose_email", new Dictionary<string, object?> { ["to"] = recipient, ["subject"] = subject, ["body"] = body }, .95);
            }
        }

        match = RxMatch(t, """^(?:сравни|сопоставь)\s+(?:содержимое\s+)?(?:файлы|файл)\s+(.+?)\s+(?:и|с|со)\s+(?:(?:файлы|файл|файлом)\s+)?(.+)$""");
        if (match.Success)
        {
            var left = CleanArg(match.Groups[1].Value);
            var right = CleanArg(match.Groups[2].Value);
            if (left.Length != 0 && right.Length != 0)
            {
                return Intent("compare_files", new Dictionary<string, object?> { ["left"] = left, ["right"] = right }, .93);
            }
        }

        match = RxMatch(t, """^(?:сравни|сопоставь)\s+(?:содержимое\s+)?(?:папки|папку)\s+(.+?)\s+(?:и|с|со)\s+(?:(?:папки|папку|папкой)\s+)?(.+)$""");
        if (match.Success)
        {
            var left = CleanArg(match.Groups[1].Value);
            var right = CleanArg(match.Groups[2].Value);
            if (left.Length != 0 && right.Length != 0)
            {
                return Intent("compare_folders", new Dictionary<string, object?> { ["left"] = left, ["right"] = right, ["limit"] = 8 }, .93);
            }
        }

        match = RxMatch(t, """^скопируй\s+текст\s+(?!в\s+буфер(?:\s+обмена)?$)(.+)$""");
        if (match.Success)
        {
            var text = match.Groups[1].Value.Trim().Trim('"', '«', '»');
            if (text.Length != 0)
            {
                return Intent("set_clipboard", new Dictionary<string, object?> { ["text"] = text }, .9);
            }
        }

        match = RxMatch(t, """^(?:скопируй|запиши)\s+в\s+буфер(?:\s+обмена)?\s+(.+)$""");
        if (match.Success)
        {
            var text = match.Groups[1].Value.Trim().Trim('"', '«', '»');
            if (text.Length != 0)
            {
                return Intent("set_clipboard", new Dictionary<string, object?> { ["text"] = text }, .93);
            }
        }

        match = RxMatch(t, """^(?:скопируй|запиши)\s+(?:текст\s+)?(.+?)\s+в\s+буфер(?:\s+обмена)?$""");
        if (match.Success)
        {
            var text = match.Groups[1].Value.Trim().Trim('"', '«', '»');
            if (text.Length != 0)
            {
                return Intent("set_clipboard", new Dictionary<string, object?> { ["text"] = text }, .93);
            }
        }

        match = RxMatch(t, """^(?:найди|поищи)\s+текст\s+(.+?)\s+в\s+(?:файлах|документах)(?:\s+в\s+(?:папке\s+)?(.+))?$""");
        if (match.Success)
        {
            var query = CleanArg(match.Groups[1].Value);
            if (query.Length >= 2)
            {
                return Intent("search_text_in_files", new Dictionary<string, object?> { ["query"] = query, ["folder"] = CleanFolder(match.Groups[2].Value), ["limit"] = 10 }, .94);
            }
        }

        match = RxMatch(t, """^(?:найди|покажи)\s+(?:(?:самые\s+)?(?:большие|крупные)\s+файлы|(?:самый\s+)?(?:большой|крупный)\s+файл)(?:\s+в\s+(?:папке\s+)?(.+))?$""");
        if (match.Success)
        {
            return Intent("find_large_files", new Dictionary<string, object?> { ["folder"] = CleanFolder(match.Groups[1].Value), ["limit"] = 10 }, .94);
        }

        match = RxMatch(t, """^что\s+занимает\s+(?:больше всего\s+)?место(?:\s+на\s+диске)?\s+в\s+(?:папке\s+)?(.+)$""");
        if (match.Success)
        {
            return Intent("find_large_files", new Dictionary<string, object?> { ["folder"] = CleanFolder(match.Groups[1].Value), ["limit"] = 10 }, .93);
        }

        if (RxFullMatch(t, """что\s+занимает\s+(?:больше всего\s+)?место(?:\s+на\s+диске)?|почему\s+(?:заполнен|заканчивается)\s+диск"""))
        {
            return Intent("find_large_files", new Dictionary<string, object?> { ["folder"] = string.Empty, ["limit"] = 10 }, .93);
        }

        match = RxMatch(t, """^(?:найди|поищи)\s+папку\s+(.+)$""");
        if (match.Success)
        {
            var (query, folder) = SplitLocation(match.Groups[1].Value);
            return Intent("search_folders", new Dictionary<string, object?> { ["query"] = query, ["folder"] = folder }, .94);
        }

        match = RxMatch(t, """^где\s+(?:лежит\s+)?(?:файл|документ)\s+(.+?)\??$""");
        if (match.Success)
        {
            var (whereQuery, whereFolder) = SplitLocation(match.Groups[1].Value);
            return Intent("search_files", new Dictionary<string, object?> { ["query"] = whereQuery, ["folder"] = whereFolder }, .92);
        }

        match = RxMatch(t, """^(?:найди|поищи)\s+(?:файл\s+|документ\s+)?(.+?\.[A-Za-z0-9]{1,10})\s+в\s+(?:папке\s+)?(.+?)$""");
        if (match.Success && HasOpenableLocalFileExtension(match.Groups[1].Value))
        {
            return Intent("search_files", new Dictionary<string, object?> { ["query"] = CleanArg(match.Groups[1].Value), ["folder"] = CleanFolder(match.Groups[2].Value) }, .94);
        }

        match = RxMatch(t, """^(?:найди|поищи)\s+(?:файл\s+|документ\s+)?(.+?\.[A-Za-z0-9]{1,10})\s+на\s+компьютере$""");
        if (match.Success && HasOpenableLocalFileExtension(match.Groups[1].Value))
        {
            return Intent("search_files", new Dictionary<string, object?> { ["query"] = CleanArg(match.Groups[1].Value), ["folder"] = string.Empty }, .94);
        }

        match = RxMatch(t, """^(?:найди|поищи)\s+файлы\s+(.+)$""");
        if (match.Success)
        {
            var (query, folder) = SplitLocation(match.Groups[1].Value);
            return Intent("search_files", new Dictionary<string, object?> { ["query"] = query, ["folder"] = folder }, .94);
        }

        match = RxMatch(t, """^(?:найди|поищи)\s+файл\s+(.+)$""");
        if (match.Success)
        {
            var (query, folder) = SplitLocation(match.Groups[1].Value);
            return Intent("search_files", new Dictionary<string, object?> { ["query"] = query, ["folder"] = folder }, .94);
        }

        match = RxMatch(t, """^(?:найди|поищи)\s+(?:архив|zip-архив|zip)\s+(.+)$""");
        if (match.Success)
        {
            var (query, folder) = SplitLocation(match.Groups[1].Value);
            return Intent("search_files", new Dictionary<string, object?> { ["query"] = query, ["folder"] = folder }, .94);
        }

        match = RxMatch(t, """^(?:найди|поищи)\s+(?:документ|таблицу|презентацию)\s+(.+)$""");
        if (match.Success)
        {
            var (query, folder) = SplitLocation(match.Groups[1].Value);
            return Intent("search_files", new Dictionary<string, object?> { ["query"] = query, ["folder"] = folder }, .94);
        }

        match = RxMatch(t, """^(?:найди|поищи)\s+проект\s+(.+)$""");
        if (match.Success)
        {
            var (query, folder) = SplitLocation(match.Groups[1].Value);
            return Intent("search_folders", new Dictionary<string, object?> { ["query"] = query, ["folder"] = folder }, .94);
        }

        match = RxMatch(t, """^(?:(?:проанализируй|анализируй)\s+лист|(?:покажи|посчитай)\s+статистику\s+(?:по\s+)?листу)\s+(.+?)\s+(?:в|из)\s+(?:таблице|таблицы|файле|книге)\s+(.+?)\s*$""");
        if (match.Success)
        {
            var sheet = CleanArg(match.Groups[1].Value);
            var source = CleanArg(match.Groups[2].Value);
            if (sheet.Length != 0 && source.Length != 0)
            {
                return Intent("analyze_table", new Dictionary<string, object?> { ["path"] = source, ["sheet"] = sheet }, .96);
            }
        }

        match = RxMatch(t, """^(?:(?:проанализируй|анализируй)\s+(?:csv(?:\s+файл)?|tsv(?:\s+файл)?|таблицу|табличный\s+файл)|(?:сделай|подготовь)\s+анализ\s+таблицы|(?:покажи|посчитай)\s+статистику\s+(?:по\s+)?таблице)\s+(.+?)\s*$""");
        if (match.Success)
        {
            var rest = match.Groups[1].Value.Trim();
            var sheet = string.Empty;
            var sheetMatch = RxMatch(rest, """^(.+?\.xlsx[\"'«»]?)\s+(?:лист|sheet)\s+(.+)$""");
            if (sheetMatch.Success)
            {
                rest = sheetMatch.Groups[1].Value;
                sheet = CleanArg(sheetMatch.Groups[2].Value);
            }

            var source = CleanArg(rest);
            if (source.Length != 0)
            {
                var args = new Dictionary<string, object?> { ["path"] = source };
                if (sheet.Length != 0)
                {
                    args["sheet"] = sheet;
                }

                return Intent("analyze_table", args, .95);
            }
        }

        match = RxMatch(t, """^(?:(?:резюмируй|обобщи)\s+(?:документ|файл)|(?:сделай|создай|подготовь)\s+(?:краткое\s+)?резюме\s+(?:(?:документа|файла)|по\s+(?:документу|файлу))|(?:подготовь|сделай)\s+выжимку\s+из\s+(?:документа|файла))\s+(.+?)\s*$""");
        if (match.Success)
        {
            var rest = match.Groups[1].Value.Trim();
            var target = string.Empty;
            var targetMatch = RxMatch(rest, """\s+в\s+(документ\s+)?(\"[^\"]+\"|.+?)\s*$""");
            if (targetMatch.Success)
            {
                var candidate = CleanArg(targetMatch.Groups[2].Value);
                var explicitTarget = targetMatch.Groups[1].Success || candidate.EndsWith(".docx", StringComparison.OrdinalIgnoreCase) || candidate.Contains('/') || candidate.Contains('\\');
                if (candidate.Length != 0 && explicitTarget)
                {
                    target = candidate;
                    rest = rest[..targetMatch.Index].Trim();
                }
            }

            var source = CleanArg(rest);
            if (target.Length != 0 && !BaseName(target).Contains('.'))
            {
                target += ".docx";
            }

            if (source.Length != 0)
            {
                return Intent("summarize_document", new Dictionary<string, object?> { ["source"] = source, ["path"] = target }, .95);
            }
        }

        match = RxMatch(t, """^(?:(?:проанализируй|анализируй)\s+(?:код\s+|архитектуру\s+)?проект(?:а)?|(?:подготовь|сделай)\s+анализ\s+(?:кода\s+)?проекта)\s+(.+?)\s*$""");
        if (match.Success)
        {
            var rest = match.Groups[1].Value.Trim();
            var target = string.Empty;
            var targetMatch = RxMatch(rest, """\s+в\s+(документ\s+)?(\"[^\"]+\"|.+?)\s*$""");
            if (targetMatch.Success)
            {
                var candidate = CleanArg(targetMatch.Groups[2].Value);
                var explicitTarget = targetMatch.Groups[1].Success || candidate.EndsWith(".docx", StringComparison.OrdinalIgnoreCase) || candidate.Contains('/') || candidate.Contains('\\');
                if (candidate.Length != 0 && explicitTarget)
                {
                    target = candidate;
                    rest = rest[..targetMatch.Index].Trim();
                }
            }

            var source = RegexFor("""^(?:в\s+(?:папке|директории)|по\s+пути)\s+""").Replace(rest.Trim(), string.Empty);
            source = CleanArg(source);
            if (target.Length != 0 && !BaseName(target).Contains('.'))
            {
                target += ".docx";
            }

            if (source.Length != 0)
            {
                return Intent("analyze_project", new Dictionary<string, object?> { ["folder"] = source, ["path"] = target }, .95);
            }
        }

        match = RxMatch(t, """^(?:подготовь|создай|сделай)\s+документ\s+(?:о|об|по|про)\s+(.+?\S)\s*$""");
        if (match.Success)
        {
            var documentTopic = NormalizeSingleWordRussianTopic(match.Groups[1].Value.Trim());
            if (documentTopic.Length >= 3)
            {
                var documentStem = PresentationFileStem(documentTopic);
                return Intent("compile_research_report", new Dictionary<string, object?>
                {
                    ["topic"] = documentTopic,
                    ["path"] = "документ - " + documentStem + ".docx",
                    ["auto_version"] = true,
                }, .93);
            }
        }

        match = RxMatch(t, """^(?:подготовь|создай|сделай)\s+(?:powerpoint\s+)?(?:(?:красивую|хорошую|аккуратную|интересную)\s+)?(?:презентацию|powerpoint|пауэрпоинт)\s+(?:(?:на\s+тему|о|об|по|про)\s+)?(?!.*\s+с\s+текстом\s+)(.+?\S)\s*$""");
        if (match.Success)
        {
            var topicAndLocation = match.Groups[1].Value.Trim();
            var leadingSlideCount = RxMatch(topicAndLocation, """^на\s+(\d{1,2})\s+слайд(?:а|ов)?\s+(?:(?:про|о|об|по|на\s+тему)\s+)?(.+)$""");
            if (leadingSlideCount.Success)
            {
                topicAndLocation = leadingSlideCount.Groups[2].Value.Trim() + " на " + leadingSlideCount.Groups[1].Value + " слайдов";
            }

            topicAndLocation = RegexFor("""\s+в\s+(?:формате\s+)?(?:pptx|powerpoint)(?=\s|$)""").Replace(topicAndLocation, string.Empty).Trim();
            topicAndLocation = RegexFor("""\s+(?:и\s+)?сохрани(?:те)?(?:\s+(?:файл|её|ее|его))?\s+(?=(?:на|в)\s+)""").Replace(topicAndLocation, " ").Trim();
            var customFileName = string.Empty;
            var customFileMatch = RxMatch(topicAndLocation, """\s+(?:как|с\s+именем)\s+([^/\\]+?\.pptx)\s*$""");
            if (customFileMatch.Success)
            {
                customFileName = CleanArg(customFileMatch.Groups[1].Value);
                topicAndLocation = topicAndLocation[..customFileMatch.Index].Trim();
            }

            var customFolder = RxMatch(topicAndLocation, """\s+в\s+папке\s+(.+?)\s*$""");
            var explicitFolder = string.Empty;
            if (customFolder.Success)
            {
                explicitFolder = SanitizeRelativeWindowsPath(CleanArg(customFolder.Groups[1].Value));
                topicAndLocation = topicAndLocation[..customFolder.Index].Trim();
            }

            var (topic, folder) = SplitLocation(topicAndLocation);
            if (explicitFolder.Length != 0)
            {
                folder = explicitFolder;
            }

            topic = RegexFor("""\s+с\s+(?:картинками|изображениями|фото|фотографиями)$""").Replace(topic, string.Empty).Trim();
            topic = RegexFor("""\s+в\s+powerpoint$""").Replace(topic, string.Empty).Trim();
            topic = NormalizeSingleWordRussianTopic(topic);
            var slideCount = 0;
            var slideCountMatch = RxMatch(topic, """\s+на\s+(\d{1,2})\s+слайд(?:а|ов)?$""");
            if (slideCountMatch.Success && int.TryParse(slideCountMatch.Groups[1].Value, out var requestedSlideCount))
            {
                slideCount = Math.Clamp(requestedSlideCount, 4, 20);
                topic = topic[..slideCountMatch.Index].Trim();
            }

            if (topic.Length >= 3)
            {
                var cleaned = RegexFor("""[<>:"/\\|?*\x00-\x1f]+""").Replace(topic, " ");
                cleaned = string.Join(' ', cleaned.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim(' ', '.');
                if (cleaned.Length == 0)
                {
                    cleaned = "тема";
                }

                var filename = customFileName.Length != 0 && SafeName(customFileName) && !customFileName.Contains("..", StringComparison.Ordinal)
                    ? customFileName
                    : "презентация - " + cleaned[..Math.Min(48, cleaned.Length)].TrimEnd(' ', '.') + ".pptx";
                var target = folder.Length == 0 ? filename : FolderAlias(folder) + "/" + filename;
                var arguments = new Dictionary<string, object?> { ["topic"] = topic, ["path"] = target, ["auto_version"] = true };
                if (slideCount != 0)
                {
                    arguments["slide_count"] = slideCount;
                }

                return Intent("compile_research_report", arguments, .94);
            }
        }

        match = RxMatch(t, """^(?:подготовь|создай|сделай)\s+(?:аналитический\s+|аналитическую\s+)?(отч[её]т|доклад|презентацию)\s+(?:о|об|по|про)\s+(.+?)\s+в\s+(?:(документ|презентацию)\s+)?(?:\"([^\"]+)\"|(\S+))\s*$""");
        if (match.Success)
        {
            var target = CleanArg(match.Groups[4].Success ? match.Groups[4].Value : match.Groups[5].Value);
            var basename = BaseName(target);
            var bareAmbiguous = !match.Groups[3].Success && !match.Groups[4].Success && target.Length != 0 && !basename.Contains('.') && !target.Contains('/') && !target.Contains('\\');
            var presentation = string.Equals(match.Groups[1].Value, "презентацию", StringComparison.OrdinalIgnoreCase) || string.Equals(match.Groups[3].Value, "презентацию", StringComparison.OrdinalIgnoreCase);
            if (presentation && !basename.Contains('.'))
            {
                target += ".pptx";
            }
            else if (!basename.Contains('.'))
            {
                target += ".docx";
            }

            if (target.Length != 0 && !bareAmbiguous)
            {
                return Intent("compile_research_report", new Dictionary<string, object?> { ["topic"] = NormalizeSingleWordRussianTopic(match.Groups[2].Value.Trim()), ["path"] = target }, .95);
            }
        }

        match = RxMatch(t, """^(?:подготовь|создай|сделай)\s+(?:аналитический\s+|аналитическую\s+)?(отч[её]т|доклад|презентацию)\s+(?:о|об|по|про)\s+(.+?)\s*$""");
        if (match.Success)
        {
            var topic = NormalizeSingleWordRussianTopic(match.Groups[2].Value.Trim());
            var presentation = string.Equals(match.Groups[1].Value, "презентацию", StringComparison.OrdinalIgnoreCase);
            var cleaned = RegexFor("""[<>:"/\\|?*\x00-\x1f]+""").Replace(topic, " ");
            cleaned = string.Join(' ', cleaned.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim(' ', '.');
            if (cleaned.Length == 0)
            {
                cleaned = "тема";
            }

            var prefix = presentation ? "аналитическая презентация - " : "аналитический отчет - ";
            var suffix = presentation ? ".pptx" : ".docx";
            var target = prefix + cleaned[..Math.Min(48, cleaned.Length)].TrimEnd(' ', '.') + suffix;
            return Intent("compile_research_report", new Dictionary<string, object?> { ["topic"] = topic, ["path"] = target, ["auto_version"] = true }, .93);
        }

        match = RxMatch(t, """^(?:собери|подготовь)\s+(?:материалы|источники)\s+(?:о|об|по)\s+(.+?)\s+в\s+(?:(документ|презентацию)\s+)?(?:\"([^\"]+)\"|(\S+))\s*$""");
        if (match.Success)
        {
            var target = CleanArg(match.Groups[3].Success ? match.Groups[3].Value : match.Groups[4].Value);
            var basename = BaseName(target);
            if (string.Equals(match.Groups[2].Value, "презентацию", StringComparison.OrdinalIgnoreCase) && !basename.Contains('.'))
            {
                target += ".pptx";
            }
            else if (!basename.Contains('.'))
            {
                target += ".docx";
            }

            if (target.Length != 0)
            {
                return Intent("compile_research_report", new Dictionary<string, object?> { ["topic"] = NormalizeSingleWordRussianTopic(match.Groups[1].Value.Trim()), ["path"] = target }, .95);
            }
        }

        match = RxMatch(t, """^(?:найди|поищи|собери)\s+(?:в\s+интернете\s+)?(?:информацию|материалы|источники)\s+(?:о|об|по)\s+(.+)$""");
        if (match.Success)
        {
            return Intent("search_web_results", new Dictionary<string, object?> { ["query"] = match.Groups[1].Value.Trim(), ["max_results"] = 5 }, .94);
        }

        match = RxMatch(t, """^(?:найди|поищи)\s+все\s+([a-z0-9]{2,5})\s+файлы(?:\s+в\s+(?:папке\s+)?(.+))?$""");
        if (match.Success)
        {
            var extensionQuery = match.Groups[1].Value.TrimStart('.');
            if (extensionQuery.Length >= 2)
            {
                return Intent("search_files", new Dictionary<string, object?> { ["query"] = extensionQuery, ["folder"] = CleanFolder(match.Groups[2].Value) }, .94);
            }
        }

        match = RxMatch(t, """^(?:найди|поищи|покажи|извлеки)\s+(?:контакты|контактную\s+информацию|email|e-mail|телефоны?)\s+(?:на\s+(?:сайте|странице)\s+|с\s+(?:сайта|страницы)\s+)((?:https?://)?[\w.-]+\.[a-zа-я]{2,}(?:/\S*)?)$""");
        if (match.Success)
        {
            return Intent("extract_webpage_contacts", new Dictionary<string, object?> { ["url"] = match.Groups[1].Value.Trim().TrimEnd('.', ',', '!', '?', ')', ']') }, .94);
        }

        match = RxMatch(t, """^(?:найди|поищи|покажи)\s+(?<query>.+?)\s+(?:на\s+(?:сайте|странице)|с\s+(?:сайта|страницы))\s+(?<url>(?:https?://)?[\w.-]+\.[a-zа-я]{2,}(?:/\S*)?)$""");
        if (match.Success)
        {
            var pageQuery = match.Groups["query"].Value.Trim().Trim('"', '\'', '«', '»').TrimEnd('.', ',', '!', '?').Trim();
            if (pageQuery.Length >= 2 && pageQuery.Length <= 300 && !pageQuery.Any(char.IsControl))
            {
                return Intent("search_webpage_text", new Dictionary<string, object?>
                {
                    ["url"] = match.Groups["url"].Value.Trim().TrimEnd('.', ',', '!', '?', ')', ']'),
                    ["query"] = pageQuery,
                }, .93);
            }
        }

        match = RxMatch(t, """^(?:найди|поищи|загугли)\s+(?:в\s+интернете\s+|в\s+гугле\s+)?(.+)$""");
        if (match.Success && !RxMatch(match.Groups[1].Value, """^(?:файл|папку)\b""").Success)
        {
            var query = match.Groups[1].Value.Trim();
            if (!RxMatch(query, """^(?:на\s+(?:н[её]м|сайте|странице)|on\s+the\s+(?:site|page))\b""").Success)
            {
                if (HasOpenableLocalFileExtension(query))
                {
                    return Intent("search_files", new Dictionary<string, object?> { ["query"] = query, ["folder"] = string.Empty }, .9);
                }

                return Intent("search_web", new Dictionary<string, object?> { ["query"] = query }, .92);
            }
        }

        match = RxMatch(t, """^закрой\s+процесс\s+(.+)$""");
        if (!match.Success)
        {
            match = RxMatch(t, """^(?:заверши|завершить|убей|останови)\s+(?:процесс\s+|приложение\s+|программу\s+)?(.+)$""");
        }
        if (match.Success && CleanArg(match.Groups[1].Value).Length >= 2)
        {
            return Intent("terminate_process", new Dictionary<string, object?> { ["name"] = CleanArg(match.Groups[1].Value) }, .94);
        }


        return null;
    }

    private static string NormalizeSingleWordRussianTopic(string topic)
    {
        var trimmed = topic.Trim();
        if (trimmed.Length <= 4 || trimmed.Any(char.IsWhiteSpace) || !trimmed.All(char.IsLetter))
        {
            return trimmed;
        }

        if (trimmed.EndsWith('ю') && !trimmed.EndsWith("ью", StringComparison.Ordinal) && !trimmed.EndsWith("ею", StringComparison.Ordinal))
        {
            return trimmed[..^1] + "я";
        }

        return trimmed.EndsWith('у') ? trimmed[..^1] + "а" : trimmed;
    }
}
