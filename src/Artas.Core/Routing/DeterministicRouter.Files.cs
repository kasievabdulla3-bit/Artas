namespace Artas.Core.Routing;

public static partial class DeterministicRouter
{
    private static IReadOnlyList<FastIntent>? MatchContextualFileSequence(string t)
    {
        var parts = SplitSequence(t);
        if (parts.Count == 2 && RxIsMatch(parts[1].Trim().ToLowerInvariant(), """^(?:открой|покажи)\s+(?:е[её]|его|этот\s+файл|эту\s+папку)[.!]?$"""))
        {
            var created = MatchOne(parts[0]);
            if (created?.Tool == "create_file" && created.Arguments.TryGetValue("path", out var filePath) && filePath is string createdFile && createdFile.Length != 0)
            {
                return [created, Intent("open_file", new Dictionary<string, object?> { ["path"] = createdFile }, .92)];
            }

            if (created?.Tool == "compile_research_report" && created.Arguments.TryGetValue("path", out var reportPath) && reportPath is string createdReport && createdReport.Length != 0)
            {
                return [created, Intent("open_file", new Dictionary<string, object?> { ["path"] = createdReport }, .92)];
            }

            if (created?.Tool == "create_folder" && created.Arguments.TryGetValue("path", out var folderPath) && folderPath is string createdFolder && createdFolder.Length != 0)
            {
                return [created, Intent("open_folder", new Dictionary<string, object?> { ["path"] = createdFolder }, .92)];
            }

            if (created?.Tool == "create_archive"
                && created.Arguments.TryGetValue("destination", out var archivePath)
                && archivePath is string createdArchive
                && createdArchive.Length != 0)
            {
                return [created, Intent("open_file", new Dictionary<string, object?> { ["path"] = createdArchive }, .9)];
            }
        }

        var presentationSequence = RxMatch(t, """^(?:создай|сделай)\s+папку(?:\s+(.+?))?\s+и\s+(?:(?:создай|сделай|подготовь)\s+)?в\s+не[еёй]\s+(?:powerpoint\s+)?презентацию\s+(?:(?:на\s+тему|о|об|по|про)\s+)?(.+?)\s*$""");
        if (presentationSequence.Success)
        {
            var sequenceFolder = LocatedName(presentationSequence.Groups[1].Value, "Новая папка");
            var topic = CleanArg(presentationSequence.Groups[2].Value).Trim('"', '«', '»');
            var slideCount = 0;
            var slideCountMatch = RxMatch(topic, """\s+на\s+(\d{1,2})\s+слайд(?:а|ов)?$""");
            if (slideCountMatch.Success && int.TryParse(slideCountMatch.Groups[1].Value, out var requestedSlideCount))
            {
                slideCount = Math.Clamp(requestedSlideCount, 4, 20);
                topic = topic[..slideCountMatch.Index].Trim();
            }

            if (SafeName(sequenceFolder) && topic.Length is >= 2 and <= 140 && !topic.Any(char.IsControl))
            {
                var target = sequenceFolder + "/презентация - " + PresentationFileStem(topic) + ".pptx";
                return
                [
                    Intent("create_folder", new Dictionary<string, object?> { ["path"] = sequenceFolder }, .94),
                    Intent("compile_research_report", slideCount == 0
                        ? new Dictionary<string, object?> { ["topic"] = topic, ["path"] = target, ["auto_version"] = true }
                        : new Dictionary<string, object?> { ["topic"] = topic, ["path"] = target, ["slide_count"] = slideCount, ["auto_version"] = true }, .9),
                ];
            }
        }

        var fileSequence = RxMatch(t, """^(?:создай|сделай)\s+папку(?:\s+(.+?))?\s+(?:и|затем|потом)\s+(?:(?:создай|сделай)\s+)?в\s+не[еёй]\s+(файл|документ)\s+(.+?)(?:\s+с\s+текстом\s+(.+))?$""");
        if (!fileSequence.Success)
        {
            fileSequence = RxMatch(t, """^(?:создай|сделай)\s+папку(?:\s+(.+?))?\s+(?:и|затем|потом)\s+(?:(?:создай|сделай)\s+)?(файл|документ)\s+(.+?)\s+в\s+не[еёй](?:\s+с\s+текстом\s+(.+))?$""");
        }

        if (fileSequence.Success)
        {
            var sequenceFolder = LocatedName(fileSequence.Groups[1].Value, "Новая папка");
            var wantsDocument = fileSequence.Groups[2].Value.Equals("документ", StringComparison.OrdinalIgnoreCase);
            var fileName = CleanArg(fileSequence.Groups[3].Value);
            var content = fileSequence.Groups[4].Success ? fileSequence.Groups[4].Value.Trim() : string.Empty;
            if (SafeName(sequenceFolder) && SafeName(fileName) && content.Length <= 20000 && !content.Any(char.IsControl))
            {
                if (!PathHasExtension(fileName))
                {
                    fileName += wantsDocument ? ".docx" : ".txt";
                }

                var target = SanitizeRelativeWindowsPath(sequenceFolder + "/" + fileName);
                return
                [
                    Intent("create_folder", new Dictionary<string, object?> { ["path"] = sequenceFolder }, .94),
                    Intent("create_file", new Dictionary<string, object?> { ["path"] = target, ["content"] = content }, .92),
                ];
            }
        }

        var match = RxMatch(t, """^(?:создай|создать)\s+папку\s+(.+?)\s+(?:и|затем|потом)\s+(перемести|передвинь|перенеси|скопируй|копируй)\s+(?:туда|в\s+не[её])\s+(?:(?:файл|папку|каталог)\s+)?(.+)$""");
        if (!match.Success)
        {
            match = RxMatch(t, """^(?:создай|создать)\s+папку\s+(.+?)\s+(?:и|затем|потом)\s+(перемести|передвинь|перенеси|скопируй|копируй)\s+(?:(?:файл|папку|каталог)\s+)?(.+?)\s+(?:туда|в\s+не[её])$""");
        }

        if (!match.Success)
        {
            return null;
        }

        var folder = LocatedName(match.Groups[1].Value, "Новая папка");
        var verb = match.Groups[2].Value.ToLowerInvariant();
        var source = LocatedMoveSource(CleanArg(match.Groups[3].Value));
        if (folder.Length == 0 || source.Length == 0)
        {
            return null;
        }

        var transferTool = verb.StartsWith("ск", StringComparison.Ordinal) || verb.StartsWith("коп", StringComparison.Ordinal)
            ? "copy_path"
            : "move_path";
        return
        [
            Intent("create_folder", new Dictionary<string, object?> { ["path"] = folder }, .95),
            Intent(transferTool, new Dictionary<string, object?> { ["source"] = source, ["destination"] = folder }, .93),
        ];
    }

    private static FastIntent? MatchFilesAndDocuments(string t, string low)
    {
        // A spoken overwrite must include an explicit content marker; do not treat a request
        // such as "измени файл, добавь вывод" as literal replacement content.
        var edit = RxMatch(t, """^(?:измени|обнови|поменяй)\s+(?:содержимое\s+)?(?:файл[а]?|документ[а]?)\s+("[^"]+"|\S+\.(?:txt|md|csv|json|log|xml|yaml|yml|ini))\s+(?:на\s+текст|текстом|новый\s+текст)\s+(.+)$""");
        if (edit.Success)
            return Intent("overwrite_file",new Dictionary<string,object?> { ["path"] = CleanArg(edit.Groups[1].Value), ["content"] = edit.Groups[2].Value },.95);

        var exactReplaceMatch = RxMatch(t, """^замени\s+в\s+файле\s+(\S+)\s+[«\"](.+?)[»\"]\s+на\s+[«\"](.*?)[»\"](\s+везде)?[.,]?$""");
        if (exactReplaceMatch.Success)
        {
            return Intent("replace_in_file", new Dictionary<string, object?>
            {
                ["path"] = CleanArg(exactReplaceMatch.Groups[1].Value),
                ["old_text"] = exactReplaceMatch.Groups[2].Value,
                ["new_text"] = exactReplaceMatch.Groups[3].Value,
                ["replace_all"] = exactReplaceMatch.Groups[4].Success,
            }, .92);
        }

        var replaceMatch = RxMatch(t, """^(?:замени|поменяй|измени)\s+(все\s+)?(.+?)\s+на\s+(.+?)\s+в\s+файле\s+((?:"[^"]+"|\S+))$""");
        string? replacePath = null;
        string? replaceOldText = null;
        string? replaceNewText = null;
        var replaceAll = false;
        if (replaceMatch.Success)
        {
            replaceAll = replaceMatch.Groups[1].Success && replaceMatch.Groups[1].Value.Trim().Length != 0;
            replaceOldText = replaceMatch.Groups[2].Value.Trim().Trim('"', '«', '»');
            replaceNewText = replaceMatch.Groups[3].Value;
            replacePath = replaceMatch.Groups[4].Value.Trim().Trim('"');
        }
        else
        {
            replaceMatch = RxMatch(t, """^(?:замени|поменяй|измени)\s+(все\s+)?в\s+файле\s+((?:"[^"]+"|\S+))\s+(.+?)\s+на\s+(.+)$""");
            if (replaceMatch.Success)
            {
                replaceAll = replaceMatch.Groups[1].Success && replaceMatch.Groups[1].Value.Trim().Length != 0;
                replacePath = replaceMatch.Groups[2].Value.Trim().Trim('"');
                replaceOldText = replaceMatch.Groups[3].Value.Trim().Trim('"', '«', '»');
                replaceNewText = replaceMatch.Groups[4].Value;
            }
        }

        if (!string.IsNullOrWhiteSpace(replacePath) && !string.IsNullOrWhiteSpace(replaceOldText) && replaceNewText is not null && replaceNewText.Length <= 20000 && !replaceNewText.Any(char.IsControl))
        {
            return Intent("replace_in_file", new Dictionary<string, object?>
            {
                ["path"] = replacePath,
                ["old_text"] = replaceOldText,
                ["new_text"] = replaceNewText,
                ["replace_all"] = replaceAll,
            }, .9);
        }

        var postposedWordFormat = RxMatch(t, """^((?:создай|сделай)\s+)(документ|файл)\s+(word|ворд)\s+(.+)$""");
        if (postposedWordFormat.Success)
        {
            t = postposedWordFormat.Groups[1].Value + postposedWordFormat.Groups[3].Value + " " + postposedWordFormat.Groups[2].Value + " " + postposedWordFormat.Groups[4].Value;
        }

        var postposedExcelFormat = RxMatch(t, """^((?:создай|сделай)\s+)(таблицу|файл)\s+(excel|эксель|иксель)\s+(.+)$""");
        if (postposedExcelFormat.Success)
        {
            t = postposedExcelFormat.Groups[1].Value + postposedExcelFormat.Groups[3].Value + " " + postposedExcelFormat.Groups[2].Value + " " + postposedExcelFormat.Groups[4].Value;
        }

        t = RegexFor("""\bтекстовый\s+файл\b""").Replace(t, "файл");

        var namedFolderMatch = RxMatch(t, """^(?:создай|сделай)\s+(?:новую\s+)?папку\s+на\s+(?:мо[её]м\s+)?рабочем\s+столе\s*,?\s+назови\s+е[её]\s+(.+?)$""");
        if (!namedFolderMatch.Success)
        {
            namedFolderMatch = RxMatch(t, """^(?:создай|сделай)\s+(?:новую\s+)?папку\s+назови\s+е[её]\s+(.+?)\s+на\s+(?:мо[её]м\s+)?рабочем\s+столе$""");
        }

        if (namedFolderMatch.Success)
        {
            var namedFolder = CleanArg(namedFolderMatch.Groups[1].Value).Trim('"', '«', '»');
            if (SafeName(namedFolder))
            {
                return Intent("create_folder", new Dictionary<string, object?> { ["path"] = SanitizeRelativeWindowsPath("рабочий стол/" + namedFolder) }, .95);
            }
        }

        var match = RxMatch(t, """^(?:создай|сделай)\s+(?:новую\s+)?папку(?:\s+(.+))?$""");
        if (match.Success)
        {
            var path = LocatedName(match.Groups[1].Value, "Новая папка");
            if (!path.StartsWith("и ", StringComparison.OrdinalIgnoreCase) && SafeName(path))
            {
                return Intent("create_folder", new Dictionary<string, object?> { ["path"] = path }, .96);
            }
        }

        match = RxMatch(t, """^(?:напечатай|введи|набери|напиши)(?:\s+текст)?\s+(.+?)\s+в\s+окне\s+(.+)$""");
        if (match.Success)
        {
            var text = match.Groups[1].Value.Trim().Trim('"', '«', '»');
            var window = CleanArg(match.Groups[2].Value);
            if (text.Length != 0 && window.Length != 0)
            {
                return Intent("type_text", new Dictionary<string, object?> { ["text"] = text, ["window_title"] = window }, .91);
            }
        }

        match = RxMatch(t, """^очисти\s+(?:файл|документ)\s+(?:\"([^\"]+)\"|(\S+))$""");
        if (match.Success)
        {
            var clearPath = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
            return Intent("overwrite_file", new Dictionary<string, object?> { ["path"] = clearPath, ["content"] = string.Empty }, .94);
        }

        match = RxMatch(t, """^(?:перезапиши|замени\s+содержимое)\s+(?:файл|документ)?\s*(?:\"([^\"]+)\"|(\S+\.(?:txt|md|csv|json|log|xml|yaml|yml|ini)))\s+(?:текстом\s+|на\s+)?(.+)$""");
        if (match.Success)
        {
            var overwritePath = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
            return Intent("overwrite_file", new Dictionary<string, object?> { ["path"] = overwritePath, ["content"] = match.Groups[3].Value }, .92);
        }

        match = RxMatch(t, """^(?:напиши|запиши|допиши|добавь)\s+(?:текст\s+)?в\s+(?:него|н[её]м|нем|не[её]|этот\s+файл|созданный\s+файл)\s+(.+)$""");
        if (match.Success)
        {
            return Intent("append_file", new Dictionary<string, object?> { ["path"] = "$last-created-artifact", ["content"] = match.Groups[1].Value }, .9);
        }

        match = RxMatch(t, """^(?:напиши|запиши|допиши|добавь)\s+(?:текст\s+)?(.+?)\s+в\s+(?:него|н[её]м|нем|не[её]|этот\s+файл|созданный\s+файл)[.!]?$""");
        if (match.Success)
        {
            return Intent("append_file", new Dictionary<string, object?> { ["path"] = "$last-created-artifact", ["content"] = match.Groups[1].Value }, .88);
        }

        match = RxMatch(t, """^(?:напечатай|введи|набери|напиши)(?:\s+текст)?\s+в\s+(?:блокноте|блокнот)\s+(.+?)[.!]?$""");
        if (match.Success)
        {
            var noteText = match.Groups[1].Value.Trim().Trim('"', '«', '»');
            if (noteText.Length != 0)
            {
                return Intent("type_text", new Dictionary<string, object?> { ["text"] = noteText, ["window_title"] = "блокнот" }, .9);
            }
        }

        match = RxMatch(t, """^(?:напечатай|введи|набери|напиши)(?:\s+текст)?\s+(.+?)\s+в\s+(?:блокноте|блокнот)[.!]?$""");
        if (match.Success)
        {
            var noteText = match.Groups[1].Value.Trim().Trim('"', '«', '»');
            if (noteText.Length != 0)
            {
                return Intent("type_text", new Dictionary<string, object?> { ["text"] = noteText, ["window_title"] = "блокнот" }, .88);
            }
        }

        match = RxMatch(t, """^(?:напечатай|введи|набери|напиши)(?:\s+текст)?\s+(.+?)\s+в\s+(?:активном|текущем)\s+окне[.!]?$""");
        if (match.Success)
        {
            var activeText = match.Groups[1].Value.Trim().Trim('"', '«', '»');
            if (activeText.Length != 0)
            {
                return Intent("type_text", new Dictionary<string, object?> { ["text"] = activeText }, .9);
            }
        }

        match = RxMatch(t, """^(?:напечатай|введи|набери|напиши)(?:\s+текст)?\s+(?!в\s+файл(?:е|а|у)?\s)(.+?)[.!]?$""");
        if (match.Success && !RxIsMatch(match.Groups[1].Value, """\s+в\s+окне\s+"""))
        {
            var text = match.Groups[1].Value.Trim().Trim('"', '«', '»');
            if (text.Length != 0)
            {
                return Intent("type_text", new Dictionary<string, object?> { ["text"] = text }, .87);
            }
        }

        match = RxMatch(t, """^вставь\s+текст\s+(?!из\s+буфера)(.+)$""");
        if (match.Success)
        {
            var text = match.Groups[1].Value.Trim().Trim('"', '«', '»');
            if (text.Length != 0)
            {
                return Intent("type_text", new Dictionary<string, object?> { ["text"] = text }, .89);
            }
        }

        if (RxFullMatch(low, """вставь(?:\s+текст)?(?:\s+из\s+буфера(?:\s+обмена)?)?"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "ctrl+v" }, .93);
        }

        if (RxFullMatch(low, """скопируй\s+(?:выделенное|выделенный\s+текст)"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "ctrl+c" }, .93);
        }

        if (RxFullMatch(low, """вырежи\s+(?:выделенное|выделенный\s+текст)"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "ctrl+x" }, .93);
        }

        if (RxFullMatch(low, """сохрани(?:\s+(?:документ|файл))?"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "ctrl+s" }, .94);
        }

        if (RxFullMatch(low, """(?:отмени(?:\s+действие)?|верни\s+назад|верни\s+действие)"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "ctrl+z" }, .94);
        }

        if (RxFullMatch(low, """повтори(?:\s+действие)?"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "ctrl+y" }, .94);
        }

        if (RxFullMatch(low, """выдели\s+(?:вс[её]|весь\s+текст)"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "ctrl+a" }, .94);
        }

        match = RxMatch(t, """^вставь\s+(?:текст\s+)?(?:из\s+буфера(?:\s+обмена)?\s+)?в\s+окне\s+(.+)$""");
        if (match.Success)
        {
            var window = CleanArg(match.Groups[1].Value);
            if (window.Length != 0)
            {
                return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "ctrl+v", ["window_title"] = window }, .93);
            }
        }

        if (RxFullMatch(low, """(?:покажи|выведи)\s+(?:элементы|кнопки)(?:\s+интерфейса)?(?:\s+(?:активного\s+|текущего\s+)?окна)?|что\s+можно\s+нажать|какие\s+(?:кнопки|элементы)(?:\s+есть)?(?:\s+на\s+экране)?"""))
        {
            return Intent("list_window_elements", new Dictionary<string, object?> { ["max_items"] = 60 }, .9);
        }

        match = RxMatch(t, """^(?:покажи|выведи)\s+(?:элементы|кнопки)(?:\s+интерфейса)?\s+окна\s+(.+)$""");
        if (!match.Success)
        {
            match = RxMatch(t, """^(?:какие\s+(?:элементы|кнопки)\s+есть|что\s+можно\s+нажать)\s+в\s+окне\s+(.+)$""");
        }

        if (match.Success)
        {
            return Intent("list_window_elements", new Dictionary<string, object?> { ["window_title"] = match.Groups[1].Value.Trim(' ', '.'), ["max_items"] = 60 }, .91);
        }

        match = RxMatch(t, """^(?:нажми|кликни)(?:\s+на)?\s+(?:(правой|левой)\s+кнопкой\s+)?(?:по\s+)?(?:кнопку|кнопке|элемент|элементу|ссылку|ссылке|пункт(?:\s+меню)?)\s+(?!enter\b|энтер\b|esc\b|escape\b|эскейп\b|ескейп\b|tab\b|таб\b|space\b|пробел\b)(.+?)\s+в\s+окне\s+(.+)$""");
        if (match.Success)
        {
            var element = CleanArg(match.Groups[2].Value).Trim().Trim('"', '«', '»');
            var window = CleanArg(match.Groups[3].Value);
            if (element.Length != 0 && window.Length != 0)
            {
                var button = match.Groups[1].Value.StartsWith("прав", StringComparison.OrdinalIgnoreCase) ? "right" : "left";
                return Intent("click_element", new Dictionary<string, object?> { ["element_name"] = element, ["window_title"] = window, ["button"] = button }, .91);
            }
        }

        match = RxMatch(t, """^нажми\s+(?:сочетание\s+|клавиши\s+|клавишу\s+)?(.+?)\s+в\s+окне\s+(.+)$""");
        if (match.Success)
        {
            var keys = RegexFor("""\s*\+\s*""").Replace(CleanArg(match.Groups[1].Value).ToLowerInvariant(), "+");
            var window = CleanArg(match.Groups[2].Value);
            if (keys.Length != 0 && window.Length != 0)
            {
                return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = keys, ["window_title"] = window }, .91);
            }
        }

        match = RxMatch(t, """^(?:нажми|кликни)(?:\s+на)?\s+(?:(правой|левой)\s+кнопкой\s+)?(?:по\s+)?(?:кнопку|кнопке|элемент|элементу|ссылку|ссылке|пункт(?:\s+меню)?)\s+(?!enter\b|энтер\b|esc\b|escape\b|эскейп\b|ескейп\b|tab\b|таб\b|space\b|пробел\b)(.+?)[.!]?$""");
        if (match.Success)
        {
            var element = CleanArg(match.Groups[2].Value).Trim().Trim('"', '«', '»');
            if (element.Length != 0)
            {
                var button = match.Groups[1].Value.StartsWith("прав", StringComparison.OrdinalIgnoreCase) ? "right" : "left";
                return Intent("click_element", new Dictionary<string, object?> { ["element_name"] = element, ["button"] = button }, .88);
            }
        }

        var keyInput = RegexFor("""\bpage\s+down\b""").Replace(t, "page_down");
        keyInput = RegexFor("""\bpage\s+up\b""").Replace(keyInput, "page_up");
        keyInput = RegexFor("""\b(ctrl|control|контрл|alt|альт|shift|шифт|win|вин)\s+""").Replace(keyInput, "$1+");
        match = RxMatch(keyInput, """^нажми\s+(?:сочетание\s+|клавиши\s+|клавишу\s+)?((?:ctrl|control|контрл|alt|альт|shift|шифт|win|вин)\s*\+\s*\w+(?:\+\w+)*|enter|энтер|ввод|escape|esc|эскейп|ескейп|space|пробел|tab|таб|табуляция|backspace|бэкспейс|delete|del|дел|home|хоум|end|энд|page_up|pageup|page_down|pagedown|up|down|left|right|вверх|вниз|влево|вправо|стрелка\s+вверх|стрелка\s+вниз|стрелка\s+влево|стрелка\s+вправо|стрелку\s+вверх|стрелку\s+вниз|стрелку\s+влево|стрелку\s+вправо|f(?:[1-9]|1[0-9]|2[0-4]))[.!]?$""");
        if (match.Success)
        {
            var keys = RegexFor("""\s*\+\s*""").Replace(CleanArg(match.Groups[1].Value).ToLowerInvariant(), "+");
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = keys }, .88);
        }

        match = RxMatch(t, """^(?:перемести|передвинь|подведи|наведи)\s+(?:курсор|мышь|мышку|указатель)\s+(?:на|в|к)\s*(?:точку\s+|координаты\s+)?(-?\d{1,6})\s*[,xх ]\s*(-?\d{1,6})(?:\s+в\s+окне\s+(.+))?$""");
        if (match.Success)
        {
            var arguments = new Dictionary<string, object?> { ["x"] = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), ["y"] = int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) };
            var window = CleanArg(match.Groups[3].Value);
            if (window.Length != 0)
            {
                arguments["window_title"] = window;
            }

            return Intent("move_cursor", arguments, .94);
        }

        match = RxMatch(t, """^(дважды\s+)?кликни\s+(?:(левой|правой|средней)\s+кнопкой\s+)?(?:мыши\s+)?(\d+)\s*[,xх ]\s*(\d+)(?:\s+в\s+окне\s+(.+))?$""");
        if (match.Success)
        {
            var button = match.Groups[2].Value switch
            {
                "правой" => "right",
                "средней" => "middle",
                _ => "left",
            };
            var arguments = new Dictionary<string, object?>
            {
                ["x"] = int.Parse(match.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture),
                ["y"] = int.Parse(match.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture),
                ["button"] = button,
                ["double"] = match.Groups[1].Success,
            };
            var window = CleanArg(match.Groups[5].Value);
            if (window.Length != 0)
            {
                arguments["window_title"] = window;
            }

            return Intent("click_cursor", arguments, .93);
        }

        if (RxFullMatch(low, """(?:правый\s+клик|кликни\s+правой(?:\s+кнопкой)?(?:\s+мыши)?)"""))
        {
            return Intent("click_cursor", new Dictionary<string, object?> { ["button"] = "right", ["double"] = false }, .91);
        }

        if (RxFullMatch(low, """(?:прокрути|пролистай|скролль|скролл)\s+(?:страницу\s+|экран\s+)?вниз"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "page_down" }, .9);
        }

        if (RxFullMatch(low, """(?:прокрути|пролистай|скролль|скролл)\s+(?:страницу\s+|экран\s+)?вверх"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "page_up" }, .9);
        }

        match = RxMatch(t, """^(правый\s+клик|двойной\s+клик)(?:\s+(?:в\s+точке|в|на))?\s*(-?\d+)\s*[,xх ]\s*(-?\d+)(?:\s+в\s+окне\s+(.+))?$""");
        if (match.Success)
        {
            var arguments = new Dictionary<string, object?>
            {
                ["x"] = int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture),
                ["y"] = int.Parse(match.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture),
                ["button"] = match.Groups[1].Value.StartsWith("правый", StringComparison.OrdinalIgnoreCase) ? "right" : "left",
                ["double"] = match.Groups[1].Value.StartsWith("двойной", StringComparison.OrdinalIgnoreCase),
            };
            if (match.Groups[4].Success)
            {
                arguments["window_title"] = CleanArg(match.Groups[4].Value);
            }

            return Intent("click_cursor", arguments, .93);
        }

        match = RxMatch(t, """^(дважды\s+)?кликни\s+(?:(левой|правой|средней)\s+кнопкой\s+)?(?:мыши\s+)?(?:в\s+точк[еу]\s+|в|на)\s*(-?\d+)\s*[,xх ]\s*(-?\d+)(?:\s+в\s+окне\s+(.+))?$""");
        if (match.Success)
        {
            var button = match.Groups[2].Value switch
            {
                "правой" => "right",
                "средней" => "middle",
                _ => "left",
            };
            var arguments = new Dictionary<string, object?>
            {
                ["x"] = int.Parse(match.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture),
                ["y"] = int.Parse(match.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture),
                ["button"] = button,
                ["double"] = match.Groups[1].Success,
            };
            var window = CleanArg(match.Groups[5].Value);
            if (window.Length != 0)
            {
                arguments["window_title"] = window;
            }

            return Intent("click_cursor", arguments, .93);
        }

        match = RxMatch(t, """^(?:прокрути|пролистай)\s+(вверх|вниз|влево|вправо)(?:\s+на\s+(\d+)\s+(?:шаг|шага|шагов|раз|раза))?\s+(?:в|на)\s*(-?\d+)\s*[,xх ]\s*(-?\d+)(?:\s+в\s+окне\s+(.+))?$""");
        if (match.Success)
        {
            var direction = match.Groups[1].Value switch
            {
                "вверх" => "up",
                "влево" => "left",
                "вправо" => "right",
                _ => "down",
            };
            var arguments = new Dictionary<string, object?>
            {
                ["x"] = int.Parse(match.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture),
                ["y"] = int.Parse(match.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture),
                ["direction"] = direction,
                ["steps"] = match.Groups[2].Success ? int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) : 3,
            };
            var window = CleanArg(match.Groups[5].Value);
            if (window.Length != 0)
            {
                arguments["window_title"] = window;
            }

            return Intent("scroll_cursor", arguments, .93);
        }

        if (RxFullMatch(low, """(?:двойной\s+клик|дважды\s+кликни|кликни\s+дважды)"""))
        {
            return Intent("click_cursor", new Dictionary<string, object?> { ["button"] = "left", ["double"] = true }, .92);
        }

        match = RxMatch(t, """^(дважды\s+)?кликни(?:\s+(?:(левой|правой|средней)\s+кнопкой(?:\s+мыши)?|мыш(?:кой|ью)))?[.!]?$""");
        if (match.Success)
        {
            var russianButton = match.Groups[2].Success ? match.Groups[2].Value.ToLowerInvariant() : "left";
            var button = russianButton.StartsWith("прав", StringComparison.Ordinal) ? "right" : russianButton.StartsWith("сред", StringComparison.Ordinal) ? "middle" : "left";
            return Intent("click_cursor", new Dictionary<string, object?>
            {
                ["button"] = button,
                ["double"] = match.Groups[1].Success,
            }, .9);
        }

        if (low is "нажми кнопку enter" or "нажми кнопку энтер")
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "enter" }, .93);
        }

        match = RxMatch(t, """^нажми\s+кнопку\s+(enter|энтер|esc|escape|эскейп|ескейп|tab|таб|space|пробел|backspace|бэкспейс|delete|del|дел|home|end|хоум|энд|вверх|вниз|влево|вправо)[.!]?$""");
        if (match.Success)
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = match.Groups[1].Value.Trim() }, .92);
        }

        match = RxMatch(t, """^нажми\s+(?:на\s+)?клавишу\s+(.+?)[.!]?$""");
        if (match.Success)
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = match.Groups[1].Value.Trim() }, .92);
        }

        match = RxMatch(t, """^(?:нажми|кликни)\s+на\s+(?!клавишу\s+)(?:кнопку\s+|элемент\s+|ссылку\s+)?(.+?)[.!]?$""");
        if (match.Success)
        {
            var pressedElement = CleanArg(match.Groups[1].Value).Trim().Trim('"', '«', '»');
            if (pressedElement.Length != 0 && !pressedElement.Any(char.IsDigit))
            {
                return Intent("click_element", new Dictionary<string, object?> { ["element_name"] = pressedElement, ["button"] = "left" }, .87);
            }
        }

        match = RxMatch(t, """^(?:правый\s+клик|кликни\s+правой\s+кнопкой(?:\s+мыши)?)(?:\s+(?:по|на))\s+(?:(?:кнопке|кнопку|элементу|элемент|файлу|файл|папке|папку|ссылке|ссылку|значку|значок|иконке|иконку)\s+)?(.+?)[.!]?$""");
        if (match.Success)
        {
            var rightElement = CleanArg(match.Groups[1].Value).Trim().Trim('"', '«', '»');
            if (rightElement.Length != 0)
            {
                return Intent("click_element", new Dictionary<string, object?> { ["element_name"] = rightElement, ["button"] = "right" }, .88);
            }
        }

        match = RxMatch(t, """^(?:двойной\s+клик|кликни\s+дважды|дважды\s+кликни)(?:\s+(?:по|на))\s+(?:(?:кнопке|кнопку|элементу|элемент|файлу|файл|папке|папку|ссылке|ссылку|значку|значок|иконке|иконку)\s+)?(.+?)[.!]?$""");
        if (match.Success)
        {
            var doubleElement = CleanArg(match.Groups[1].Value).Trim().Trim('"', '«', '»');
            if (doubleElement.Length != 0)
            {
                return Intent("click_element", new Dictionary<string, object?> { ["element_name"] = doubleElement, ["button"] = "left", ["double"] = true }, .89);
            }
        }

        if (RxFullMatch(low, """(?:нажми|кликни)\s+правой\s+кнопкой(?:\s+мыши)?"""))
        {
            return Intent("click_cursor", new Dictionary<string, object?> { ["button"] = "right" }, .92);
        }

        if (RxFullMatch(low, """нажми\s+(?:левой\s+кнопкой(?:\s+мыши)?|кнопкой\s+мыши)"""))
        {
            return Intent("click_cursor", new Dictionary<string, object?> { ["button"] = "left", ["double"] = false }, .9);
        }

        match = RxMatch(t, """^нажми\s+(?!на\s+|клавишу\s+)(?:кнопку\s+)?(.+?)[.!]?$""");
        if (match.Success)
        {
            var pressedElement = CleanArg(match.Groups[1].Value).Trim().Trim('"', '«', '»');
            if (pressedElement.Length != 0 && !pressedElement.Any(char.IsDigit) && !pressedElement.Contains('+'))
            {
                return Intent("click_element", new Dictionary<string, object?> { ["element_name"] = pressedElement, ["button"] = "left" }, .82);
            }
        }

        match = RxMatch(t, """^кликни\s+(?:по\s+)?(.+?)[.!]?$""");
        if (match.Success)
        {
            var element = CleanArg(match.Groups[1].Value).Trim().Trim('"', '«', '»');
            if (element.Length != 0 && !element.Any(char.IsDigit))
            {
                return Intent("click_element", new Dictionary<string, object?> { ["element_name"] = element, ["button"] = "left" }, .84);
            }
        }

        match = RxMatch(t, """^(?:перетащи|потяни)\s+(?:курсор\s+)?(?:с|из)\s*(-?\d+)\s*[,xх ]\s*(-?\d+)\s+(?:на|в|до)\s*(-?\d+)\s*[,xх ]\s*(-?\d+)(?:\s+(левой|правой|средней)\s+кнопкой)?(?:\s+в\s+окне\s+(.+))?$""");
        if (match.Success)
        {
            var button = match.Groups[5].Value switch
            {
                "правой" => "right",
                "средней" => "middle",
                _ => "left",
            };
            var arguments = new Dictionary<string, object?>
            {
                ["start_x"] = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture),
                ["start_y"] = int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture),
                ["end_x"] = int.Parse(match.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture),
                ["end_y"] = int.Parse(match.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture),
                ["button"] = button,
            };
            var window = CleanArg(match.Groups[6].Value);
            if (window.Length != 0)
            {
                arguments["window_title"] = window;
            }

            return Intent("drag_cursor", arguments, .93);
        }

        match = RxMatch(t, """^(?:напиши|запиши)\s+в\s+файл\s+(?:\"([^\"]+)\"|(\S+\.(?:txt|md|docx|xlsx|csv|json|rtf|pptx|pdf)))\s+(.+)$""");
        if (match.Success)
        {
            var writePath = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
            var writeTool = writePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? "create_file" : "append_file";
            var content = RegexFor("""^(?:текст|строку)\s+""").Replace(match.Groups[3].Value.Trim(), string.Empty);
            return Intent(writeTool, new Dictionary<string, object?> { ["path"] = writePath, ["content"] = content }, .93);
        }

        match = RxMatch(t, """^(?:создай|сделай)\s+(?:pdf|пдф)\s+(?:(?:документ|файл)\s+)?(.+?)\s+с\s+текстом\s+(.+)$""");
        if (match.Success)
        {
            var name = LocatedName(match.Groups[1].Value, "Новый PDF документ");
            if (name.Length != 0)
            {
                if (!name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                {
                    name += ".pdf";
                }

                return Intent("create_file", new Dictionary<string, object?> { ["path"] = name, ["content"] = match.Groups[2].Value.Trim() }, .94);
            }
        }

        match = RxMatch(t, """^(?:создай|сделай)\s+(?:pdf|пдф)(?:\s+(?:документ|файл))?\s*(?:\s+(.+))?$""");
        if (match.Success)
        {
            var name = LocatedName(match.Groups[1].Value, "Новый PDF документ");
            if (name.Length != 0)
            {
                if (!name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                {
                    name += ".pdf";
                }

                return Intent("create_file", new Dictionary<string, object?> { ["path"] = name, ["content"] = string.Empty }, .91);
            }
        }

        match = RxMatch(t, """^(?:создай|сделай)\s+(?:powerpoint\s+)?презентацию\s+(.+?)\s+с\s+текстом\s+(.+)$""");
        if (match.Success)
        {
            var name = LocatedName(match.Groups[1].Value, "Новая презентация");
            if (name.Length != 0)
            {
                if (!name.EndsWith(".pptx", StringComparison.OrdinalIgnoreCase))
                {
                    name += ".pptx";
                }

                return Intent("create_file", new Dictionary<string, object?> { ["path"] = name, ["content"] = match.Groups[2].Value.Trim() }, .94);
            }
        }

        match = RxMatch(t, """^(?:создай|сделай)\s+(?:powerpoint\s+)?презентацию(?:\s+(.+))?$""");
        if (match.Success)
        {
            var name = LocatedName(match.Groups[1].Value, "Новая презентация");
            if (name.Length != 0)
            {
                if (!name.EndsWith(".pptx", StringComparison.OrdinalIgnoreCase))
                {
                    name += ".pptx";
                }

                return Intent("create_file", new Dictionary<string, object?> { ["path"] = name, ["content"] = string.Empty }, .91);
            }
        }

        match = RxMatch(t, """^(?:создай|сделай)\s+(?:(word|ворд)\s+)?(?:документ|файл)\s+(.+?)\s+в\s+папке\s+(.+?)(?:\s+с\s+текстом\s+(.+))?$""");
        if (match.Success)
        {
            var wantsDocumentInFolder = match.Groups[1].Success || match.Groups[2].Value.EndsWith(".docx", StringComparison.OrdinalIgnoreCase);
            var fileNameInFolder = CleanArg(match.Groups[2].Value);
            var folderForFile = LocatedName(match.Groups[3].Value, "Новая папка");
            if (SafeName(fileNameInFolder) && SafeName(folderForFile))
            {
                if (!PathHasExtension(fileNameInFolder))
                {
                    fileNameInFolder += wantsDocumentInFolder ? ".docx" : ".txt";
                }

                return Intent("create_file", new Dictionary<string, object?> { ["path"] = SanitizeRelativeWindowsPath(folderForFile + "/" + fileNameInFolder), ["content"] = match.Groups[4].Success ? match.Groups[4].Value : string.Empty }, .93);
            }
        }

        match = RxMatch(t, """^(?:создай|сделай)\s+(?:(word|ворд)\s+)?(?:документ|файл)\s+(.+?)\s+с\s+текстом\s+(.+)$""");
        if (match.Success)
        {
            var rawName = match.Groups[2].Value.Trim();
            var wantsDocx = match.Groups[1].Success || rawName.EndsWith(".docx", StringComparison.OrdinalIgnoreCase);
            var name = LocatedName(rawName, wantsDocx ? "Новый документ" : "Новый файл");
            if (SafeName(name))
            {
                if (wantsDocx && !name.EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
                {
                    name += ".docx";
                }
                else if (!wantsDocx && !BaseName(name).Contains('.'))
                {
                    name += ".txt";
                }

                return Intent("create_file", new Dictionary<string, object?> { ["path"] = name, ["content"] = match.Groups[3].Value }, .93);
            }
        }

        match = RxMatch(t, """^(?:создай|сделай)\s+(?:(word|ворд)\s+)?(?:документ|файл)(?:\s+(.*))?$""");
        if (match.Success)
        {
            var wantsDocx = match.Groups[1].Success;
            var name = LocatedName(match.Groups[2].Value, wantsDocx ? "Новый документ" : "Новый файл");
            if (SafeName(name))
            {
                if (wantsDocx && !name.EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
                {
                    name += ".docx";
                }
                else if (!wantsDocx && !BaseName(name).Contains('.'))
                {
                    name += ".txt";
                }

                return Intent("create_file", new Dictionary<string, object?> { ["path"] = name, ["content"] = string.Empty }, .9);
            }
        }

        match = RxMatch(t, """^(?:создай|сделай)\s+таблицу\s+(.+?)(?:\s+с\s+текстом\s+(.+))?$""");
        if (match.Success)
        {
            var name = LocatedName(match.Groups[1].Value, "Новая таблица");
            if (SafeName(name))
            {
                if (!name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
                {
                    name += ".xlsx";
                }

                return Intent("create_file", new Dictionary<string, object?> { ["path"] = name, ["content"] = match.Groups[2].Success ? match.Groups[2].Value : string.Empty }, .91);
            }
        }

        match = RxMatch(t, """^(?:создай|сделай)\s+(?:excel|эксель|иксель)\s+(?:файл\s+|таблицу\s+)?(.+?)\s+с\s+текстом\s+(.+)$""");
        if (match.Success)
        {
            var name = LocatedName(match.Groups[1].Value, "Новая таблица");
            if (SafeName(name))
            {
                if (!name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
                {
                    name += ".xlsx";
                }

                return Intent("create_file", new Dictionary<string, object?> { ["path"] = name, ["content"] = match.Groups[2].Value }, .94);
            }
        }

        match = RxMatch(t, """^(?:создай|сделай)\s+(?:excel|эксель|иксель)\s+(?:файл\s+|таблицу\s+)?(.*)$""");
        if (match.Success)
        {
            var name = LocatedName(match.Groups[1].Value, "Новая таблица");
            if (SafeName(name))
            {
                if (!name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
                {
                    name += ".xlsx";
                }

                return Intent("create_file", new Dictionary<string, object?> { ["path"] = name, ["content"] = string.Empty }, .92);
            }
        }

        match = RxMatch(t, """^создай\s+архив\s+(.+?)\s+из\s+(?:(?:файла|папки|каталога)\s+)?(.+)$""");
        if (match.Success)
        {
            var destination = CleanArg(match.Groups[1].Value);
            var source = CleanArg(match.Groups[2].Value);
            if (source.Length != 0 && destination.Length != 0)
            {
                return Intent("create_archive", new Dictionary<string, object?> { ["source"] = source, ["destination"] = destination }, .92);
            }
        }

        match = RxMatch(t, """^(?:архивируй|сожми)\s+(?:(?:файл|папку|каталог)\s+)?(.+?)\s+(?:в|как)\s+(?:архив\s+)?(.+)$""");
        if (match.Success)
        {
            var source = CleanArg(match.Groups[1].Value);
            var destination = CleanArg(match.Groups[2].Value);
            if (source.Length != 0 && destination.Length != 0)
            {
                return Intent("create_archive", new Dictionary<string, object?> { ["source"] = source, ["destination"] = destination }, .91);
            }
        }

        match = RxMatch(t, """^(?:архивируй|сожми)\s+(?:(?:файл|папку|каталог)\s+)?(.+)$""");
        if (match.Success)
        {
            var source = CleanArg(match.Groups[1].Value);
            if (source.Length != 0)
            {
                return Intent("create_archive", new Dictionary<string, object?> { ["source"] = source, ["destination"] = string.Empty }, .89);
            }
        }

        match = RxMatch(t, """^(?:что|что написано|что находится)\s+в\s+(?:файле|документе)\s+(.+?)\??$""");
        if (match.Success)
        {
            return Intent("read_text_file", new Dictionary<string, object?> { ["path"] = LocatedExistingPath(CleanArg(match.Groups[1].Value)), ["max_chars"] = 20000 }, .94);
        }

        match = RxMatch(t, """^создай\s+(?:zip\s+)?архив\s+(?:(?:файла|папки|каталога)\s+)?(.+)$""");
        if (match.Success)
        {
            var source = CleanArg(match.Groups[1].Value);
            if (source.Length != 0 && !source.Contains(" из ", StringComparison.OrdinalIgnoreCase))
            {
                return Intent("create_archive", new Dictionary<string, object?> { ["source"] = source, ["destination"] = string.Empty }, .89);
            }
        }

        match = RxMatch(t, """^(?:прочитай|покажи)\s+(?:содержимое\s+)?(?:(файл|файла|документ|документа)\s+)?(.+)$""");
        if (match.Success)
        {
            var readPath = CleanArg(match.Groups[2].Value);
            var explicitFileWord = match.Groups[1].Success;
            var looksLikeFile = PathHasExtension(readPath) || readPath.Contains('/') || readPath.Contains('\\');
            if (explicitFileWord || looksLikeFile)
            {
                return Intent("read_text_file", new Dictionary<string, object?> { ["path"] = LocatedExistingPath(readPath), ["max_chars"] = 20000 }, .95);
            }
        }

        match = RxMatch(t, """^(?:допиши|добавь)\s+в\s+(?:(?:файл|документ|pdf|пдф|таблицу|презентацию)\s+)?(?:\"([^\"]+)\"|(\S+))\s+(.+)$""");
        if (match.Success)
        {
            var target = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
            var content = RegexFor("""^(?:текст|строку)\s+""").Replace(match.Groups[3].Value.Trim(), string.Empty);
            return Intent("append_file", new Dictionary<string, object?> { ["path"] = CleanArg(target), ["content"] = content }, .91);
        }

        match = RxMatch(t, """^покажи\s+(?:файлы|файл)\s+(?:в|на)\s+(.+)$""");
        if (match.Success)
        {
            return Intent("list_directory", new Dictionary<string, object?> { ["path"] = CleanFolder(match.Groups[1].Value) }, .92);
        }

        match = RxMatch(t, """^(?:покажи\s+)?(?:содержимое\s+папки|что\s+в\s+папке)\s+(.+)$""");
        if (match.Success)
        {
            return Intent("list_directory", new Dictionary<string, object?> { ["path"] = CleanArg(match.Groups[1].Value) }, .95);
        }

        match = RxMatch(t, """^(?:пакетно\s+)?(?:конвертируй|преобразуй)\s+все\s+(txt|md|csv|docx|xlsx|rtf|pptx|pdf)\s+(?:файлы|документы)?(?:\s+в\s+(?:папке\s+)?(.+?))?\s+в\s+(txt|docx|xlsx|rtf|pptx|pdf)$""");
        if (match.Success)
        {
            return Intent("convert_folder_documents", new Dictionary<string, object?>
            {
                ["folder"] = CleanFolder(match.Groups[2].Value),
                ["source_format"] = match.Groups[1].Value.ToLowerInvariant(),
                ["target_format"] = match.Groups[3].Value.ToLowerInvariant(),
                ["limit"] = 20,
            }, .94);
        }

        match = RxMatch(t, """^(?:конвертируй|преобразуй)\s+(?:(?:файл|файла|документ|документа)\s+)?(.+?)\s+(?:в|в формат)\s+(txt|docx|xlsx|rtf|pptx|pdf)(?:\s+(?:в|как)\s+(.+))?$""");
        if (match.Success)
        {
            return Intent("convert_document", new Dictionary<string, object?>
            {
                ["source"] = CleanArg(match.Groups[1].Value),
                ["target_format"] = match.Groups[2].Value.ToLowerInvariant(),
                ["destination"] = CleanDestination(match.Groups[3].Value),
            }, .94);
        }

        match = RxMatch(t, """^(?:сделай|создай)\s+копию\s+(?:(?:файла|папки|каталога)\s+)?(.+)$""");
        if (match.Success)
        {
            var source = CleanArg(match.Groups[1].Value);
            if (source.Length != 0 && !IsUnresolvedPathPronoun(source))
            {
                var locatedSource = LocatedMoveSource(source);
                return Intent("copy_path", new Dictionary<string, object?> { ["source"] = locatedSource, ["destination"] = CopyTargetName(locatedSource) }, .91);
            }
        }

        match = RxMatch(t, """^(?:скопируй|копируй|перемести|перенеси|переименуй)\s+(?:(?:файл|папку|каталог)\s+)?(.+)$""");
        if (match.Success)
        {
            var (source, destination) = SplitSourceDestination(match.Groups[1].Value);
            if (IsUnresolvedPathPronoun(source) || IsUnresolvedPathPronoun(destination))
            {
                return null;
            }

            if (source.Length != 0 && destination.Length != 0)
            {
                var tool = low.StartsWith("скопируй", StringComparison.Ordinal) || low.StartsWith("копируй", StringComparison.Ordinal) ? "copy_path" : "move_path";
                var locatedSource = LocatedMoveSource(source);
                var cleanedDestination = CleanDestination(destination);
                if (RxIsMatch(destination.Trim(), """^(?:папку|папка|каталог|директорию)\s+"""))
                {
                    var leaf = locatedSource.Split('/', '\\').LastOrDefault() ?? string.Empty;
                    if (leaf.Length != 0)
                    {
                        cleanedDestination = SanitizeRelativeWindowsPath(cleanedDestination + "/" + leaf);
                    }
                }

                return Intent(tool, new Dictionary<string, object?> { ["source"] = locatedSource, ["destination"] = cleanedDestination }, .9);
            }
        }

        match = RxMatch(t, """^(?:восстанови|верни)\s+(?:предыдущую|прежнюю)\s+версию\s+(?:(?:документа|файла)\s+)?(.+)$""");
        if (!match.Success)
        {
            match = RxMatch(t, """^отмени\s+(?:последнее\s+)?(?:редактирование|дописывание)\s+(?:(?:документа|файла)\s+)?(.+)$""");
        }

        if (match.Success)
        {
            var target = CleanArg(match.Groups[1].Value).Trim().Trim('"', '«', '»');
            if (target.Length != 0)
            {
                return Intent("restore_document_backup", new Dictionary<string, object?> { ["path"] = target }, .94);
            }
        }

        match = RxMatch(t, """^(?:распакуй|извлеки|разархивируй)\s+(?:архив\s+)?(.+)$""");
        if (match.Success)
        {
            var rawTarget = CleanArg(match.Groups[1].Value);
            var (source, destination) = SplitSourceDestination(rawTarget);
            if (source.Length == 0)
            {
                source = rawTarget;
                destination = string.Empty;
            }

            destination = RegexFor("""^(?:папку|каталог)\s+""").Replace(CleanArg(destination), string.Empty);
            if (source.Length != 0)
            {
                return Intent("extract_archive", new Dictionary<string, object?> { ["path"] = source, ["destination"] = destination }, .91);
            }
        }

        match = RxMatch(t, """^(?:удали|удалить|убери)\s+(?!(?:е[её]|его|этот\s+файл|эту\s+папку)\b)(?:(?:папку|файл|каталог)\s+)?(.+)$""");
        if (match.Success && CleanArg(match.Groups[1].Value).Length >= 2)
        {
            return Intent("delete_path", new Dictionary<string, object?> { ["path"] = LocatedExistingPath(CleanArg(match.Groups[1].Value)) }, .9);
        }

        return null;
    }

    private static string CopyTargetName(string source)
    {
        var separator = Math.Max(source.LastIndexOf('/'), source.LastIndexOf('\\'));
        var prefix = separator >= 0 ? source[..(separator + 1)] : string.Empty;
        var name = separator >= 0 ? source[(separator + 1)..] : source;
        var dot = name.LastIndexOf('.');
        return dot > 0
            ? prefix + name[..dot] + " - копия" + name[dot..]
            : prefix + name + " - копия";
    }
}
