namespace Artas.Execution.Orchestration;

internal static class AutonomousPlannerToolSelector
{
    public static IReadOnlyList<string> Select(string objective, IEnumerable<string>? additionalTools = null)
    {
        var normalized = objective.ToLowerInvariant();
        var mentionsContactDetails = normalized.Contains("контакт", StringComparison.Ordinal) || normalized.Contains("contact", StringComparison.Ordinal);
        var selected = new List<string>();

        AddIfAny(["прочит", "read text", "read file"], "read_text_file");
        AddIfAny(["содержимое папк", "список файлов", "list directory", "list files"], "list_directory");
        AddIfAny(["открой файл", "open file", "открой его", "открой этот файл", "открой найденный файл"], "open_file");
        AddIfAny(["открой папку", "open folder", "открой её", "открой ее", "открой эту папку", "открой найденную папку"], "open_folder");
        AddIfAny(["найди файл", "поищи файл", "найти файл", "поиск файлов", "search files", "find files", "найди документ", "поищи документ", "найди таблицу", "поищи таблицу", "найди презентацию", "поищи презентацию", "найди архив", "поищи архив"], "search_files");
        AddIfAny(["найди папку", "поищи папку", "найти папку", "поиск папок", "search folders", "find folders", "найди проект", "поищи проект"], "search_folders");
        AddIfAny(["создай папку", "создать папку", "create folder"], "create_folder");
        AddIfAny(["создай файл", "создать файл", "create file", "напиши файл", "сохрани текст в файл", "сохрани его в файл", "запиши текст в файл", "save text to", "write text to"], "create_file");
        var mentionsCreation = normalized.Contains("созда", StringComparison.Ordinal)
            || normalized.Contains("созна", StringComparison.Ordinal)
            || normalized.Contains("сделай", StringComparison.Ordinal)
            || normalized.Contains("сделать", StringComparison.Ordinal)
            || normalized.Contains("create", StringComparison.Ordinal)
            || normalized.Contains("make", StringComparison.Ordinal);
        if (mentionsCreation && (normalized.Contains("папк", StringComparison.Ordinal) || normalized.Contains("folder", StringComparison.Ordinal) || normalized.Contains("directory", StringComparison.Ordinal)))
        {
            Add("create_folder");
        }

        if (mentionsCreation && (normalized.Contains("файл", StringComparison.Ordinal) || normalized.Contains("file", StringComparison.Ordinal)))
        {
            Add("create_file", "create_folder", "append_file", "replace_in_file");
        }
        AddIfAny(["допиш", "append"], "append_file");
        AddIfAny(["замени в файле", "replace in file", "отредактируй файл"], "replace_in_file");
        AddIfAny(["скопир", "copy", "копи"], "copy_path");
        AddIfAny(["перемест", "перенес", "move", "переимен", "rename"], "move_path");
        AddIfAny(["удал", "delete", "remove"], "delete_path");
        var requestsBatchScanAction = (normalized.Contains("все", StringComparison.Ordinal) || normalized.Contains("all ", StringComparison.Ordinal))
            && (normalized.Contains("найди", StringComparison.Ordinal) || normalized.Contains("поищи", StringComparison.Ordinal) || normalized.Contains("find ", StringComparison.Ordinal))
            && (normalized.Contains("файл", StringComparison.Ordinal) || normalized.Contains("file", StringComparison.Ordinal) || normalized.Contains("папк", StringComparison.Ordinal) || normalized.Contains("folder", StringComparison.Ordinal));
        if (requestsBatchScanAction)
        {
            var mentionsFolder = normalized.Contains("папк", StringComparison.Ordinal) || normalized.Contains("folder", StringComparison.Ordinal);
            var mentionsFile = normalized.Contains("файл", StringComparison.Ordinal) || normalized.Contains("file", StringComparison.Ordinal);
            var scanTools = new List<string>();
            if (mentionsFolder && !mentionsFile)
            {
                scanTools.Add("search_folders");
            }
            else
            {
                scanTools.Add("search_files");
            }

            if (normalized.Contains("текст", StringComparison.Ordinal) || normalized.Contains("text", StringComparison.Ordinal))
            {
                scanTools.Add("search_text_in_files");
            }

            void AddBatch(string[] triggers, string batchTool)
            {
                if (triggers.Any(trigger => normalized.Contains(trigger, StringComparison.Ordinal)))
                {
                    Add(scanTools.ToArray());
                    Add(batchTool);
                }
            }

            AddBatch(["перемест", "перенес", "move"], "batch_move_paths");
            AddBatch(["скопир", "copy", "копи"], "batch_copy_paths");
            AddBatch(["удал", "delete", "remove"], "batch_delete_paths");
        }

        AddIfAny(["сравни файл", "compare files"], "compare_files");
        AddIfAny(["сравни папк", "compare folders"], "compare_folders");
        AddIfAny(["найди текст", "поиск текста", "search text"], "search_text_in_files");
        AddIfAny(["большие файлы", "крупные файлы", "large files", "самый большой файл", "большой файл", "крупный файл"], "find_large_files");

        AddIfAny(["таблиц", "xlsx", "csv"], "analyze_table");
        AddIfAny(["анализ проекта", "проанализируй проект", "analyze project"], "analyze_project");
        AddIfAny(["суммар", "резюмир", "summar"], "summarize_document");
        AddIfAny(["восстанови документ", "restore document", "backup документ", "резерв документ"], "restore_document_backup");
        AddIfAny(["конверт", "convert"], "convert_document", "convert_folder_documents");

        AddIfAny(["архив", "zip", "сожми", "сжати"], "create_archive");
        AddIfAny(["распак", "извлеч архив", "разархив", "extract archive"], "extract_archive");

        AddIfAny(["http", "www.", "сайт", "веб-стран", "web page"], "open_url", "fetch_webpage");
        if (MentionsBareDomain(normalized))
        {
            Add("open_url", "fetch_webpage");
            if (MentionsInPageContext(normalized))
            {
                if (!mentionsContactDetails)
                {
                    AddIfAny(["найди", "поищи", "покажи", "search", "find", "show"], "search_webpage_text");
                }
            }
            else
            {
                AddIfAny(["найди", "поищи", "search", "find"], "search_web", "search_web_results");
            }
        }

        if (!mentionsContactDetails && MentionsInPageContext(normalized)
            && (normalized.Contains("сайт", StringComparison.Ordinal) || normalized.Contains("страниц", StringComparison.Ordinal) || normalized.Contains("http", StringComparison.Ordinal) || normalized.Contains("www.", StringComparison.Ordinal)))
        {
            AddIfAny(["найди", "поищи", "покажи", "search", "find", "show"], "search_webpage_text");
        }

        if (mentionsContactDetails
            && (normalized.Contains("сайт", StringComparison.Ordinal) || normalized.Contains("страниц", StringComparison.Ordinal) || normalized.Contains("http", StringComparison.Ordinal) || normalized.Contains("www.", StringComparison.Ordinal) || MentionsBareDomain(normalized)))
        {
            Add("open_url", "extract_webpage_contacts");
        }

        AddIfAny(["поищи в интернете", "search web", "веб-поиск", "онлайн", "online"], "search_web", "search_web_results");
        if (MentionsResearchWork(normalized))
        {
            Add("compile_research_report", "search_web", "search_web_results", "fetch_webpage");
        }

        if (MentionsResearchReport(normalized))
        {
            Add("compile_research_report", "search_web", "search_web_results", "fetch_webpage");
        }
        AddIfAny(["email", "e-mail", "письм", "почт"], "compose_email");

        AddIfAny(["mcp", "plugin", "плагин", "connector", "коннектор"], "mcp_call");

        AddIfAny(["запусти приложение", "открой приложение", "launch app"], "launch_app");
        var mentionsOpenOrLaunch = normalized.Contains("открой", StringComparison.Ordinal)
            || normalized.Contains("открыть", StringComparison.Ordinal)
            || normalized.Contains("запусти", StringComparison.Ordinal)
            || normalized.Contains("запустить", StringComparison.Ordinal)
            || normalized.Contains("open", StringComparison.Ordinal)
            || normalized.Contains("launch", StringComparison.Ordinal);
        var mentionsKnownNonAppTarget = normalized.Contains("файл", StringComparison.Ordinal)
            || normalized.Contains("file", StringComparison.Ordinal)
            || normalized.Contains("папк", StringComparison.Ordinal)
            || normalized.Contains("folder", StringComparison.Ordinal)
            || normalized.Contains("http", StringComparison.Ordinal)
            || normalized.Contains("www.", StringComparison.Ordinal)
            || normalized.Contains("сайт", StringComparison.Ordinal);
        if (mentionsOpenOrLaunch && !mentionsKnownNonAppTarget)
        {
            Add("launch_app");
        }
        AddIfAny(["обнови приложения", "rescan apps"], "rescan_apps");
        AddIfAny(["истори", "task history"], "get_task_history");
        AddIfAny(["терминал", "shell", "powershell", "pwsh", "cmd", "команду"], "run_shell_command");
        AddIfAny(["дата", "время", "date", "time"], "get_datetime");
        AddIfAny(["подожди", "подождать", "wait"], "wait");
        AddIfAny(["систем", "system info"], "get_system_info");
        AddIfAny(["батар", "battery"], "get_battery_status");
        AddIfAny(["процесс", "process"], "list_processes");
        AddIfAny(["сеть", "network"], "network_status");
        AddIfAny(["звук", "громк", "volume"], "get_volume", "set_volume", "change_volume", "unmute_volume");

        AddIfAny(["скажи", "озвуч", "speak", "speech"], "speak_text");
        AddIfAny(["буфер", "clipboard"], "get_clipboard", "set_clipboard");
        AddIfAny(["скриншот", "screenshot"], "take_screenshot");
        AddIfAny(["опиши экран", "describe screen"], "describe_screen");

        var mentionsWindow = normalized.Contains("окн", StringComparison.Ordinal) || normalized.Contains("window", StringComparison.Ordinal);
        var specificWindowTools = false;
        AddWindowIfAny(["список окон", "list windows"], "list_windows");
        AddWindowIfAny(["кноп", "button", "элемент", "клик", "click", "меню", "menu", "диалог", "dialog", "поле"], "click_element", "list_window_elements");
        AddWindowIfAny(["фокус", "focus", "активируй окно", "activate window"], "focus_window");
        AddWindowIfAny(["закрой окно", "close window"], "close_window");
        AddWindowIfAny(["сверни", "minimize"], "minimize_active_window");
        AddWindowIfAny(["разверни", "maximize"], "maximize_active_window");
        AddWindowIfAny(["восстанови окно", "restore window"], "restore_active_window");
        AddWindowIfAny(["snap", "прижми окно"], "snap_active_window");
        AddWindowIfAny(["координат", "coordinate", "курсор", "cursor", "мыш", "mouse"], "click_cursor", "move_cursor");
        AddWindowIfAny(["прокрут", "пролист", "scroll"], "scroll_cursor");
        AddWindowIfAny(["перетащ", "drag"], "drag_cursor");
        AddWindowIfAny(["введи", "впиши", "напечат", "type"], "type_text");
        AddWindowIfAny(["клавиш", "hotkey", "press"], "press_keys");
        if (mentionsWindow && !specificWindowTools)
        {
            AddIfAny(["окн", "window"],
                "list_windows", "list_window_elements", "focus_window", "close_window", "minimize_active_window", "maximize_active_window", "restore_active_window", "snap_active_window", "click_element", "click_cursor", "move_cursor", "scroll_cursor", "drag_cursor", "type_text", "press_keys");
        }

        var effective = selected.Count == 0 ? AutonomousPlannerToolNames.All.ToList() : selected;
        if (additionalTools is not null)
        {
            foreach (var tool in additionalTools)
            {
                if (AutonomousPlannerToolNames.All.Contains(tool, StringComparer.Ordinal) && !effective.Contains(tool, StringComparer.Ordinal))
                {
                    effective.Add(tool);
                }
            }
        }

        return effective;

        static bool MentionsInPageContext(string text) =>
            text.Contains("на нем", StringComparison.Ordinal)
            || text.Contains("на нём", StringComparison.Ordinal)
            || text.Contains("на сайте", StringComparison.Ordinal)
            || text.Contains("на странице", StringComparison.Ordinal)
            || text.Contains("on the page", StringComparison.Ordinal)
            || text.Contains("on the site", StringComparison.Ordinal)
            || text.Contains("within the site", StringComparison.Ordinal);

        static bool MentionsResearchWork(string text)
        {
            if (text.Contains("research", StringComparison.Ordinal) || text.Contains("дайджест", StringComparison.Ordinal) || text.Contains("digest", StringComparison.Ordinal))
            {
                return true;
            }

            var words = Words(text);
            for (var index = 0; index < words.Count; index++)
            {
                if (words[index] is "исследуй" or "исследовать" or "исследуем")
                {
                    return true;
                }

                if (words[index] == "исследование"
                    && (HasAdjacentResearchVerb(words, index) || HasFollowingTopicPreposition(words, index)))
                {
                    return true;
                }
            }

            return false;
        }

        static bool MentionsResearchReport(string text)
        {
            if (text.Contains("research report", StringComparison.Ordinal) || text.Contains("доклад", StringComparison.Ordinal))
            {
                return true;
            }

            var words = Words(text);
            for (var index = 0; index < words.Count; index++)
            {
                if (!words[index].StartsWith("отчет", StringComparison.Ordinal) && !words[index].StartsWith("отчёт", StringComparison.Ordinal))
                {
                    continue;
                }

                if (HasAdjacentResearchVerb(words, index) || HasFollowingTopicPreposition(words, index))
                {
                    return true;
                }
            }

            return false;
        }

        static bool HasAdjacentResearchVerb(IReadOnlyList<string> words, int reportIndex)
        {
            string[] verbs = ["подготовь", "подготовьте", "подготовить", "составь", "составьте", "составить", "создай", "создайте", "создать", "сделай", "сделайте", "сделать", "напиши", "напишите", "написать", "сформируй", "сформируйте", "сформировать", "сгенерируй", "сгенерируйте", "сгенерировать", "проведи", "проведите", "провести", "нужен", "prepare", "create", "write", "make", "conduct"];
            string[] modifiers = ["аналитический", "аналитическую", "подробный", "подробную", "полный", "полную", "короткий", "краткий", "краткую", "детальный", "финальный", "годовой", "финансовый", "технический", "short", "full", "detailed", "analytical"];
            for (var index = reportIndex - 1; index >= 0 && reportIndex - index <= 3; index--)
            {
                if (verbs.Contains(words[index], StringComparer.Ordinal))
                {
                    return true;
                }

                if (!modifiers.Contains(words[index], StringComparer.Ordinal))
                {
                    return false;
                }
            }

            return false;
        }

        static bool HasFollowingTopicPreposition(IReadOnlyList<string> words, int reportIndex) =>
            reportIndex + 1 < words.Count && words[reportIndex + 1] is "о" or "об" or "по" or "про" or "на" or "about" or "on";

        static List<string> Words(string text)
        {
            var words = new List<string>();
            var start = -1;
            for (var index = 0; index <= text.Length; index++)
            {
                var isWord = index < text.Length && char.IsLetterOrDigit(text[index]);
                if (isWord && start < 0)
                {
                    start = index;
                }
                else if (!isWord && start >= 0)
                {
                    words.Add(text[start..index]);
                    start = -1;
                }
            }

            return words;
        }

        static bool MentionsBareDomain(string text)
        {
            string[] acceptedTlds = ["com", "org", "net", "ru", "io", "ai", "dev", "edu", "gov", "info"];
            foreach (var rawToken in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                var token = rawToken.Trim('\"', '\'', '(', ')', '[', ']', '<', '>', ',', ';');
                var hostEnd = token.IndexOfAny(['/', '?', '#']);
                if (hostEnd >= 0)
                {
                    token = token[..hostEnd];
                }

                var port = token.LastIndexOf(':');
                if (port > 0 && token[(port + 1)..].All(char.IsDigit))
                {
                    token = token[..port];
                }

                var dot = token.LastIndexOf('.');
                if (dot <= 0 || dot == token.Length - 1)
                {
                    continue;
                }

                var suffix = token[(dot + 1)..].ToLowerInvariant();
                if (acceptedTlds.Contains(suffix, StringComparer.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        void AddIfAny(string[] triggers, params string[] tools)
        {
            if (triggers.Any(trigger => normalized.Contains(trigger, StringComparison.Ordinal)))
            {
                Add(tools);
            }
        }

        void Add(params string[] tools)
        {
            foreach (var tool in tools)
            {
                if (!selected.Contains(tool, StringComparer.Ordinal))
                {
                    selected.Add(tool);
                }
            }
        }

        void AddWindowIfAny(string[] triggers, params string[] tools)
        {
            if (!triggers.Any(trigger => normalized.Contains(trigger, StringComparison.Ordinal)))
            {
                return;
            }

            specificWindowTools = true;
            AddIfAny(triggers, tools);
        }
    }
}
