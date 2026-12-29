using Artas.Core.Routing;
using Xunit;

namespace Artas.Core.Tests.Routing;

public sealed class DeterministicRouterTests
{
    [Theory]
    [InlineData("создаю папку fallback-alpha", true)]
    [InlineData("сознаю папку player", true)]
    [InlineData("открой террарию", true)]
    [InlineData("как создать папку в windows", false)]
    [InlineData("расскажи как создать папку", false)]
    [InlineData("что такое папка", false)]
    public void ActionableObjectiveShapeSeparatesCommandsFromInformationalQuestions(string text, bool expected)
    {
        Assert.Equal(expected, ObjectiveShape.IsActionableObjective(text));
    }

    [Fact]
    public void Match_SystemIntentsUseExpectedTools()
    {
        AssertIntent("сделай скриншот", "take_screenshot");
        AssertIntent("что на экране", "describe_screen");
        AssertIntent("что в активном окне", "describe_screen");
        AssertIntent("информация о системе", "get_system_info");
        AssertIntent("сколько свободно на диске d", "get_system_info", "drive", "D");
        AssertIntent("сколько свободного места осталось на диске", "get_system_info");
        AssertIntent("проверь интернет", "network_status");
        AssertIntent("выключи звук", "set_volume", "level", 0L);
        AssertIntent("увеличь громкость на 15", "change_volume", "delta", 15L);
        AssertIntent("уменьши громкость на 5", "change_volume", "delta", -5L);
        AssertIntent("Какое сейчас время?", "get_datetime", "kind", "time");
        AssertIntent("сколько сейчас времени", "get_datetime", "kind", "time");
        AssertIntent("какая завтра дата", "get_datetime", "kind", "tomorrow");
        AssertIntent("что в буфере обмена", "get_clipboard");
        AssertIntent("озвучь привет", "speak_text", "text", "привет");
        AssertIntent("произнеси голосом система готова", "speak_text", "text", "система готова");
        AssertIntent("скажи голосом проверка связи", "speak_text", "text", "проверка связи");
    }

    [Fact]
    public void Match_FileAndDocumentIntentsUseExpectedTools()
    {
        AssertIntent("создай папку alpha", "create_folder", "path", "alpha");
        AssertIntent("создай документ report с текстом hello", "create_file", "path", "report.txt", "content", "hello");
        AssertIntent("создай excel таблицу продажи", "create_file", "path", "продажи.xlsx", "content", "");
        AssertIntent("прочитай файл notes.txt", "read_text_file", "path", "notes.txt", "max_chars", 20000L);
        AssertIntent("замени в файле replace-me.txt «beta» на «omega» везде", "replace_in_file", "path", "replace-me.txt", "old_text", "beta", "new_text", "omega", "replace_all", true);
        AssertIntent("допиши в файл notes.txt hello", "append_file", "path", "notes.txt", "content", "hello");
        AssertIntent("скопируй файл a.txt в папку backup", "copy_path", "source", "a.txt", "destination", "backup/a.txt");
        AssertIntent("перемести файл a.txt в папку backup", "move_path", "source", "a.txt", "destination", "backup/a.txt");
    }

    [Fact]
    public void Match_CommonDesktopCreationUsesRealKnownFolderAliasAndDefaults()
    {
        AssertIntent("сделай папку на рабочем столе", "create_folder", "path", "рабочий стол/Новая папка");
        AssertIntent("создай папку отчёты на рабочем столе", "create_folder", "path", "рабочий стол/отчёты");
        AssertIntent("создай папку на рабочем столе, назови её привет новый мир", "create_folder", "path", "рабочий стол/привет новый мир");
        AssertIntent("создай папку назови ее player на рабочем столе", "create_folder", "path", "рабочий стол/player");
        AssertIntent("создай файл заметки на рабочем столе", "create_file", "path", "рабочий стол/заметки.txt", "content", "");
        var barePresentation = Assert.Single(DeterministicRouter.Match("сделай презентацию космос на рабочем столе")!);
        Assert.Equal("compile_research_report", barePresentation.Tool);
        Assert.Equal("космос", barePresentation.Arguments["topic"]);
        Assert.Equal("рабочий стол/презентация - космос.pptx", barePresentation.Arguments["path"]);

        var formattedPresentation = Assert.Single(DeterministicRouter.Match("создай презентацию про Artas на 5 слайдов в формате PPTX и сохрани файл на рабочем столе")!);
        Assert.Equal("compile_research_report", formattedPresentation.Tool);
        Assert.Equal("Artas", formattedPresentation.Arguments["topic"]);
        Assert.Equal("рабочий стол/презентация - Artas.pptx", formattedPresentation.Arguments["path"]);
        Assert.Equal(5, formattedPresentation.Arguments["slide_count"]);

        var namedPresentation = Assert.Single(DeterministicRouter.Match("сделай презентацию про космос на 5 слайдов и сохрани на рабочем столе как CosmosPresentation.pptx")!);
        Assert.Equal("compile_research_report", namedPresentation.Tool);
        Assert.Equal("космос", namedPresentation.Arguments["topic"]);
        Assert.Equal("рабочий стол/CosmosPresentation.pptx", namedPresentation.Arguments["path"]);
        Assert.Equal(5, namedPresentation.Arguments["slide_count"]);

        var researchPresentation = Assert.Single(DeterministicRouter.Match("Проведи исследование Artas и подготовь презентацию на 5 слайдов в PPTX, сохрани на рабочем столе как ArtasPresentation.pptx")!);
        Assert.Equal("compile_research_report", researchPresentation.Tool);
        Assert.Equal("Artas", researchPresentation.Arguments["topic"]);
        Assert.Equal("рабочий стол/ArtasPresentation.pptx", researchPresentation.Arguments["path"]);
        Assert.Equal(5, researchPresentation.Arguments["slide_count"]);
    }

    [Fact]
    public void Match_TopicPresentationUsesResearchWorkflowOnDesktop()
    {
        AssertIntent("сделай презентацию на тему космос на рабочем столе", "compile_research_report", "topic", "космос", "path", "рабочий стол/презентация - космос.pptx");
        var folderPresentation = DeterministicRouter.Match("создай папку космос на рабочем столе и сделай в ней презентацию про планеты")!;
        Assert.Equal(2, folderPresentation.Count);
        Assert.Equal("create_folder", folderPresentation[0].Tool);
        Assert.Equal("рабочий стол/космос", folderPresentation[0].Arguments["path"]);
        Assert.Equal("compile_research_report", folderPresentation[1].Tool);
        Assert.Equal("рабочий стол/космос/презентация - планеты.pptx", folderPresentation[1].Arguments["path"]);
        var customFolderPresentation = DeterministicRouter.Match("сделай презентацию про космос в папке школа")!;
        Assert.Equal("compile_research_report", customFolderPresentation[0].Tool);
        Assert.Equal("школа/презентация - космос.pptx", customFolderPresentation[0].Arguments["path"]);

        var beautifulPresentation = DeterministicRouter.Match("сделай красивую презентацию про космос с картинками")!;
        Assert.Equal("compile_research_report", beautifulPresentation[0].Tool);
        Assert.Equal("космос", beautifulPresentation[0].Arguments["topic"]);

        var accusativeTopic = DeterministicRouter.Match("сделай презентацию про школу")!;
        Assert.Equal("школа", accusativeTopic[0].Arguments["topic"]);
        Assert.Equal("презентация - школа.pptx", accusativeTopic[0].Arguments["path"]);

        var fileInFolder = DeterministicRouter.Match("создай файл notes в папке school с текстом привет")!;
        Assert.Equal("create_file", fileInFolder[0].Tool);
        Assert.Equal("school/notes.txt", fileInFolder[0].Arguments["path"]);
        Assert.Equal("привет", fileInFolder[0].Arguments["content"]);

        var createMove = DeterministicRouter.Match("создай папку work на рабочем столе и перемести report.txt туда")!;
        Assert.Equal(2, createMove.Count);
        Assert.Equal("рабочий стол/work", createMove[0].Arguments["path"]);
        Assert.Equal("рабочий стол/work", createMove[1].Arguments["destination"]);

        var presentationOpen = DeterministicRouter.Match("сделай презентацию космос и открой её")!;
        Assert.Equal(2, presentationOpen.Count);
        Assert.Equal("compile_research_report", presentationOpen[0].Tool);
        Assert.Equal("open_file", presentationOpen[1].Tool);
        Assert.Equal(presentationOpen[0].Arguments["path"], presentationOpen[1].Arguments["path"]);

        var folderFile = DeterministicRouter.Match("создай папку notes и создай в ней файл todo с текстом купить молоко")!;
        Assert.Equal(2, folderFile.Count);
        Assert.Equal("notes/todo.txt", folderFile[1].Arguments["path"]);
        Assert.Equal("купить молоко", folderFile[1].Arguments["content"]);
    }

    [Fact]
    public void Match_ResearchAndWebIntentsUseExpectedTools()
    {
        AssertIntent("прочитай страницу https://example.com", "fetch_webpage", "url", "https://example.com", "max_chars", 12000L);
        AssertIntent("проанализируй таблицу workbook.xlsx лист Продажи", "analyze_table", "path", "workbook.xlsx", "sheet", "Продажи");
        AssertIntent("проанализируй лист Продажи в таблице workbook.xlsx", "analyze_table", "path", "workbook.xlsx", "sheet", "Продажи");
        AssertIntent("резюмируй документ report.docx", "summarize_document", "source", "report.docx", "path", "");
        AssertIntent("проанализируй проект folder", "analyze_project", "folder", "folder", "path", "");
        AssertIntent("найди информацию о звездах", "search_web_results", "query", "звездах", "max_results", 5L);
        AssertIntent("найди погоду", "search_web", "query", "погоду");
        AssertIntent("найди самый большой файл", "find_large_files", "folder", "", "limit", 10L);
        AssertIntent("найди архив backup.zip", "search_files", "query", "backup.zip", "folder", "");
        AssertIntent("найди документ report.txt", "search_files", "query", "report.txt", "folder", "");
        AssertIntent("найди таблицу sales.csv", "search_files", "query", "sales.csv", "folder", "");
        AssertIntent("найди проект DemoProject", "search_folders", "query", "DemoProject", "folder", "");
        AssertIntent("открой сайт youtube.com", "open_url", "url", "youtube.com");
        AssertIntent("открой ютуб", "open_url", "url", "youtube.com");
        AssertIntent("найди контакты на сайте example.com/team", "extract_webpage_contacts", "url", "example.com/team");
        AssertIntent("найди цена 42 на сайте example.com/pricing", "search_webpage_text", "url", "example.com/pricing", "query", "цена 42");
        AssertIntent("напиши письмо для user@example.com тема Привет текст Добрый день, команда", "compose_email", "to", "user@example.com", "subject", "Привет", "body", "Добрый день, команда");
        AssertIntent("составь письмо к boss@example.com с темой «Отчет» с текстом «Готово.»", "compose_email", "to", "boss@example.com", "subject", "Отчет", "body", "Готово.");
        AssertIntent("подготовь письмо для team@example.com текст Встреча перенесена", "compose_email", "to", "team@example.com", "subject", "", "body", "Встреча перенесена");
    }

    [Fact]
    public void Match_BarePronounsDoNotBecomeLiteralPathsOrApplications()
    {
        Assert.Null(DeterministicRouter.Match("открой его"));
        Assert.Null(DeterministicRouter.Match("открой её"));
        Assert.Null(DeterministicRouter.Match("удали его"));
        Assert.Null(DeterministicRouter.Match("удали её"));
    }

    [Fact]
    public void Match_WindowAndApplicationIntentsUseExpectedTools()
    {
        AssertIntent("запусти steam", "launch_app", "name", "steam");
        AssertIntent("открой папку загрузки", "open_folder", "path", "загрузки");
        AssertIntent("открой файл notes.txt", "open_file", "path", "notes.txt");
        AssertIntent("открой файл notes.txt на рабочем столе", "open_file", "path", "рабочий стол/notes.txt");
        AssertIntent("открой папку отчёты в документах", "open_folder", "path", "документы/отчёты");
        AssertIntent("переключись на окно браузер", "focus_window", "title", "браузер");
        AssertIntent("закрой окно", "close_window", "title", "");
        AssertIntent("закрой это окно", "close_window", "title", "");
        AssertIntent("подожди 2 секунды", "wait", "milliseconds", 2000L);
        var launchWait = DeterministicRouter.Match("запусти браузер и подожди 2 секунды")!;
        Assert.Equal(2, launchWait.Count);
        Assert.Equal("launch_app", launchWait[0].Tool);
        Assert.Equal("wait", launchWait[1].Tool);
        AssertIntent("запусти игру cyberpunk 2077", "launch_app", "name", "cyberpunk 2077");
        AssertIntent("закрой окно браузер", "close_window", "title", "браузер");
        AssertIntent("закрой приложение chrome", "close_window", "title", "chrome");
        AssertIntent("сверни активное окно", "minimize_active_window");
        AssertIntent("напечатай hello в окне notepad", "type_text", "text", "hello", "window_title", "notepad");
        AssertIntent("нажми ctrl+s в окне notepad", "press_keys", "keys", "ctrl+s", "window_title", "notepad");
        AssertIntent("напечатай hello", "type_text", "text", "hello");
        AssertIntent("нажми ctrl+s", "press_keys", "keys", "ctrl+s");
        AssertIntent("покажи историю браузера", "press_keys", "keys", "ctrl+h");
        AssertIntent("открой ютуб точка ком", "open_url", "url", "youtube.com");
        AssertIntent("запиши в файл notes.txt текст привет", "append_file", "path", "notes.txt", "content", "привет");
        AssertIntent("включи музыку", "press_keys", "keys", "media_play_pause", "global", true);
        AssertIntent("поставь музыку", "press_keys", "keys", "media_play_pause", "global", true);
        AssertIntent("прочитай текст на экране", "describe_screen");
        AssertIntent("разверни это приложение", "maximize_active_window");
        AssertIntent("сверни все окна хрома", "minimize_active_window", "title", "хрома", "all_windows", true);
        AssertIntent("открой диск d", "open_folder", "path", "D:/");
        AssertIntent("открой рабочий стол", "open_folder", "path", "рабочий стол");
        AssertIntent("покажи рабочий стол", "press_keys", "keys", "win+d", "global", true);
        AssertIntent("прочитай notes.txt с рабочего стола", "read_text_file", "path", "рабочий стол/notes.txt");
        AssertIntent("перейди назад", "press_keys", "keys", "alt+left");
        AssertIntent("приблизь страницу", "press_keys", "keys", "ctrl+plus");
        AssertIntent("кликни мышью", "click_cursor", "button", "left", "double", false);
        AssertIntent("сколько зарядки", "get_battery_status");
        AssertIntent("какой у меня ip", "network_status");
        AssertIntent("заблокируй ноутбук", "press_keys", "keys", "win+l", "global", true);
        AssertIntent("выключи компьютер через 10 минут", "power_control", "action", "shutdown", "delay_seconds", 600);
        AssertIntent("перезагрузи пк через 30 секунд", "power_control", "action", "restart", "delay_seconds", 30);
        AssertIntent("перезагрузи компьютер через час", "power_control", "action", "restart", "delay_seconds", 3600);
        AssertIntent("покажи файлы на рабочем столе", "list_directory", "path", "рабочий стол");
        AssertIntent("найди файл отчет.pdf на компьютере", "search_files", "query", "отчет.pdf", "folder", "");
        AssertIntent("перейди на vk.com", "open_url", "url", "vk.com");
        AssertIntent("нажми кнопку enter", "press_keys", "keys", "enter");
        AssertIntent("введи hello в активном окне", "type_text", "text", "hello");
        AssertIntent("открой последний скриншот", "open_latest_screenshot");
        AssertIntent("сделай документ про космос", "compile_research_report", "topic", "космос", "path", "документ - космос.docx");
        var folderFileSequence = DeterministicRouter.Match("создай папку test и файл a.txt в ней")!;
        Assert.Equal(2, folderFileSequence.Count);
        Assert.Equal("create_folder", folderFileSequence[0].Tool);
        Assert.Equal("create_file", folderFileSequence[1].Tool);
        Assert.Equal("test/a.txt", folderFileSequence[1].Arguments["path"]);
        AssertIntent("нажми энтер", "press_keys", "keys", "энтер");
        AssertIntent("нажми кнопку сохранить", "click_element", "element_name", "сохранить");
        AssertIntent("следи за экраном 10 секунд", "watch_screen", "duration_seconds", "10");
        AssertIntent("включи live режим", "set_live_mode", "enabled", true);
        AssertIntent("управляй мышью на 30 секунд", "set_live_mode", "seconds", 30);
        AssertIntent("включи лайв режим на 2 минуты", "set_live_mode", "seconds", 120);
        AssertIntent("перестань управлять мышью", "set_live_mode", "enabled", false);
        AssertIntent("наведи мышку на 450, 300", "move_cursor", "x", 450, "y", 300);
        AssertIntent("выполни на экране сохрани документ", "operate_screen", "goal", "сохрани документ");
        AssertIntent("управляй экраном чтобы закрыть лишнее окно", "operate_screen", "goal", "закрыть лишнее окно");
        AssertIntent("перемести курсор на 500 300", "move_cursor", "x", 500, "y", 300);
        AssertIntent("перемести курсор на 500 300 в окне Терминал", "move_cursor", "x", 500, "y", 300, "window_title", "Терминал");
        AssertIntent("прокрути вниз на 3 шага в 500 300", "scroll_cursor", "x", 500, "y", 300, "direction", "down", "steps", 3);
        AssertIntent("прокрути вверх в 500 300", "scroll_cursor", "x", 500, "y", 300, "direction", "up", "steps", 3);
        AssertIntent("пролистай вправо на 7 шагов в 500x300", "scroll_cursor", "x", 500, "y", 300, "direction", "right", "steps", 7);
        AssertIntent("прокрути вниз на 3 шага в 500 300 в окне Терминал", "scroll_cursor", "x", 500, "y", 300, "direction", "down", "steps", 3, "window_title", "Терминал");
        AssertIntent("перетащи курсор с 100 200 на 500 300", "drag_cursor", "start_x", 100, "start_y", 200, "end_x", 500, "end_y", 300, "button", "left");
        AssertIntent("потяни с 100x200 до 500 300 правой кнопкой", "drag_cursor", "start_x", 100, "start_y", 200, "end_x", 500, "end_y", 300, "button", "right");
        AssertIntent("перетащи курсор с 100 200 на 500 300 в окне Терминал", "drag_cursor", "start_x", 100, "start_y", 200, "end_x", 500, "end_y", 300, "button", "left", "window_title", "Терминал");
        AssertIntent("дважды кликни правой кнопкой в 500 300", "click_cursor", "x", 500, "y", 300, "button", "right", "double", true);
        AssertIntent("кликни в 500 300 в окне Терминал", "click_cursor", "x", 500, "y", 300, "button", "left", "double", false, "window_title", "Терминал");
        AssertIntent("перемести курсор на -500 300", "move_cursor", "x", -500, "y", 300);
        AssertIntent("кликни в -500 -300", "click_cursor", "x", -500, "y", -300, "button", "left", "double", false);
        AssertIntent("кликни", "click_cursor", "button", "left", "double", false);
        AssertIntent("дважды кликни правой кнопкой", "click_cursor", "button", "right", "double", true);
        AssertIntent("прокрути вниз на 3 шага в -500 -300", "scroll_cursor", "x", -500, "y", -300, "direction", "down", "steps", 3);
        AssertIntent("перетащи курсор с -100 -200 на -500 -300", "drag_cursor", "start_x", -100, "start_y", -200, "end_x", -500, "end_y", -300, "button", "left");
    }

    [Fact]
    public void Match_ContextualArchiveOpenAndWindowClickSequencesResolveExactLocalTargets()
    {
        var archive = DeterministicRouter.Match("создай архив docs.zip из папки documents и открой его");
        Assert.NotNull(archive);
        Assert.Equal(["create_archive", "open_file"], archive!.Select(intent => intent.Tool).ToArray());
        Assert.Equal("documents", archive[0].Arguments["source"]);
        Assert.Equal("docs.zip", archive[0].Arguments["destination"]);
        Assert.Equal("docs.zip", archive[1].Arguments["path"]);

        var windowClick = DeterministicRouter.Match("активируй окно Редактор и нажми кнопку Сохранить");
        Assert.NotNull(windowClick);
        Assert.Equal(["focus_window", "click_element"], windowClick!.Select(intent => intent.Tool).ToArray());
        Assert.Equal("Редактор", windowClick[0].Arguments["title"]);
        Assert.Equal("Сохранить", windowClick[1].Arguments["element_name"]);
        Assert.Equal("Редактор", windowClick[1].Arguments["window_title"]);
    }

    [Fact]
    public void Match_SequencesReturnEveryIntent()
    {
        var intents = DeterministicRouter.Match("создай папку alpha затем открой папку alpha");

        Assert.NotNull(intents);
        Assert.Equal(2, intents!.Count);
        Assert.Equal("create_folder", intents[0].Tool);
        Assert.Equal("open_folder", intents[1].Tool);
    }

    [Fact]
    public void Match_CreateFolderThenTransferThereResolvesContextualDestination()
    {
        var move = DeterministicRouter.Match("создай папку Existing/new и перемести туда файл notes.txt");
        Assert.NotNull(move);
        Assert.Equal(["create_folder", "move_path"], move!.Select(intent => intent.Tool).ToArray());
        Assert.Equal("Existing/new", move[0].Arguments["path"]);
        Assert.Equal("notes.txt", move[1].Arguments["source"]);
        Assert.Equal("Existing/new", move[1].Arguments["destination"]);

        var copy = DeterministicRouter.Match("создай папку backup и скопируй файл notes.txt туда");
        Assert.NotNull(copy);
        Assert.Equal(["create_folder", "copy_path"], copy!.Select(intent => intent.Tool).ToArray());
        Assert.Equal("backup", copy[1].Arguments["destination"]);
    }

    [Fact]
    public void Match_BatchScanPronounTransferDoesNotMoveLiteralPronounPath()
    {
        Assert.Null(DeterministicRouter.Match("найди все pdf файлы и перемести их в папку documents"));
    }

    [Fact]
    public void MoveScanPronounDoesNotBecomeLiteralPathMutation()
    {
        Assert.Null(DeterministicRouter.Match("найди все pdf файлы и перемести их в папку documents"));
    }

    [Fact]
    public void Match_InPagePronounSearchDoesNotBecomeBroadWebSearch()
    {
        Assert.Null(DeterministicRouter.Match("открой сайт example.com и найди на нем контакты"));
    }

    [Fact]
    public void Match_AllExtensionFilesStaysLocalFileSearch()
    {
        var intents = DeterministicRouter.Match("найди все pdf файлы в папке documents");

        Assert.NotNull(intents);
        var intent = Assert.Single(intents!);
        Assert.Equal("search_files", intent.Tool);
        Assert.Equal("pdf", intent.Arguments["query"]);
        Assert.Equal("documents", intent.Arguments["folder"]);
    }

    [Fact]
    public void Match_ResearchThenSaveReportUsesCompoundResearchReportWithoutSplitting()
    {
        var intents = DeterministicRouter.Match("исследуй тему локальных AI ассистентов и сохрани краткий отчет в файл research.docx");

        Assert.NotNull(intents);
        var intent = Assert.Single(intents!);
        Assert.Equal("compile_research_report", intent.Tool);
        Assert.Equal("локальных AI ассистентов", intent.Arguments["topic"]);
        Assert.Equal("research.docx", intent.Arguments["path"]);

        var extensionless = DeterministicRouter.Match("изучи тему локальных AI ассистентов и подготовь отчет в документ research");
        Assert.NotNull(extensionless);
        Assert.Equal("research.docx", extensionless![0].Arguments["path"]);
    }

    [Fact]
    public void Match_TransferSynonymRoutesMoveAndContextualSequence()
    {
        var direct = DeterministicRouter.Match("перенеси файл notes.txt в папку Archive");
        Assert.NotNull(direct);
        Assert.Equal("move_path", direct![0].Tool);
        Assert.Equal("notes.txt", direct[0].Arguments["source"]);
        Assert.Equal("Archive/notes.txt", direct[0].Arguments["destination"]);

        var contextual = DeterministicRouter.Match("создай папку Archive и перенеси туда файл notes.txt");
        Assert.NotNull(contextual);
        Assert.Equal(["create_folder", "move_path"], contextual!.Select(intent => intent.Tool).ToArray());
        Assert.Equal("Archive", contextual[1].Arguments["destination"]);
    }

    [Fact]
    public void Match_CreateThenOpenPronounResolvesCreatedPath()
    {
        var file = DeterministicRouter.Match("создай файл report.txt и открой его");
        Assert.NotNull(file);
        Assert.Equal(["create_file", "open_file"], file!.Select(intent => intent.Tool).ToArray());
        Assert.Equal("report.txt", file[0].Arguments["path"]);
        Assert.Equal("report.txt", file[1].Arguments["path"]);

        var folder = DeterministicRouter.Match("создай папку drafts и открой её");
        Assert.NotNull(folder);
        Assert.Equal(["create_folder", "open_folder"], folder!.Select(intent => intent.Tool).ToArray());
        Assert.Equal("drafts", folder[1].Arguments["path"]);
    }

    [Fact]
    public void Match_CommaSeparatedImperativeSequencesReturnEverySafelyRoutedIntent()
    {
        var mutatingComma = DeterministicRouter.Match("создай папку alpha, создай папку beta");
        Assert.NotNull(mutatingComma);
        Assert.Equal(["create_folder", "create_folder"], mutatingComma!.Select(intent => intent.Tool).ToArray());
        Assert.Equal("alpha", mutatingComma[0].Arguments["path"]);
        Assert.Equal("beta", mutatingComma[1].Arguments["path"]);

        var fileSequence = DeterministicRouter.Match("создай папку alpha, создай файл alpha/notes.txt с текстом hello, открой файл alpha/notes.txt");
        Assert.NotNull(fileSequence);
        Assert.Equal(["create_folder", "create_file", "open_file"], fileSequence!.Select(intent => intent.Tool).ToArray());
        Assert.Equal("alpha/notes.txt", fileSequence[1].Arguments["path"]);
        Assert.Equal("hello", fileSequence[1].Arguments["content"]);
        Assert.Equal("alpha/notes.txt", fileSequence[2].Arguments["path"]);

        var scans = DeterministicRouter.Match("сравни файлы left.txt и right.txt, найди большие файлы в проекте");
        Assert.NotNull(scans);
        Assert.Equal(["compare_files", "find_large_files"], scans!.Select(intent => intent.Tool).ToArray());
        Assert.Equal("left.txt", scans[0].Arguments["left"]);
        Assert.Equal("right.txt", scans[0].Arguments["right"]);
        Assert.Equal(".", scans[1].Arguments["folder"]);

        var semicolon = DeterministicRouter.Match("покажи большие файлы; сравни файлы left.txt и right.txt");
        Assert.NotNull(semicolon);
        Assert.Equal(["find_large_files", "compare_files"], semicolon!.Select(intent => intent.Tool).ToArray());

        var quoted = DeterministicRouter.Match("создай файл notes.txt с текстом \"first, создай папку evil\"");
        Assert.NotNull(quoted);
        Assert.Single(quoted!);
    }

    [Fact]
    public void Match_FileContentPreservesRepeatedWhitespaceAndFinalPunctuation()
    {
        var intents = DeterministicRouter.Match("создай файл notes.txt с текстом hello  world.");

        var intent = Assert.IsType<FastIntent>(Assert.Single(intents!));
        Assert.Equal("hello  world.", intent.Arguments["content"]);
    }

    [Fact]
    public void Match_QuotedSequenceSeparatorStaysInsideFileContent()
    {
        var intents = DeterministicRouter.Match("создай файл notes.txt с текстом \"hello затем создай папку evil\"");

        var intent = Assert.IsType<FastIntent>(Assert.Single(intents!));
        Assert.Equal("create_file", intent.Tool);
        Assert.Equal("\"hello затем создай папку evil\"", intent.Arguments["content"]);
    }

    [Fact]
    public void Match_SequenceSeparatorAllowsRepeatedInternalWhitespace()
    {
        var intents = DeterministicRouter.Match("создай папку alpha после  этого создай папку beta");

        Assert.Equal(2, intents!.Count);
        Assert.Equal("alpha", intents[0].Arguments["path"]);
        Assert.Equal("beta", intents[1].Arguments["path"]);
    }

    [Fact]
    public void Match_ApostropheInsideUnquotedContentDoesNotHideSequenceSeparator()
    {
        var intents = DeterministicRouter.Match("создай файл notes.txt с текстом don't stop затем создай папку beta");

        Assert.Equal(2, intents!.Count);
        Assert.Equal("create_file", intents[0].Tool);
        Assert.Equal("create_folder", intents[1].Tool);
    }

    [Fact]
    public void Match_QuotedReplacementAcceptsSentencePunctuationOutsideClosingQuote()
    {
        var intents = DeterministicRouter.Match("замени в файле notes.txt «old» на «new».");

        var intent = Assert.IsType<FastIntent>(Assert.Single(intents!));
        Assert.Equal("replace_in_file", intent.Tool);
        Assert.Equal("new", intent.Arguments["new_text"]);
    }

    [Fact]
    public void Match_QuotedSequenceSeparatorAfterEmDashStaysInsideFileContent()
    {
        var intents = DeterministicRouter.Match("создай файл notes.txt с текстом —\"hello затем создай папку evil\"");

        var intent = Assert.IsType<FastIntent>(Assert.Single(intents!));
        Assert.Equal("create_file", intent.Tool);
    }

    [Fact]
    public void Match_ExcelCreationExtractsRequestedCellText()
    {
        var intents = DeterministicRouter.Match("создай excel таблицу budget с текстом January\t100");

        var intent = Assert.IsType<FastIntent>(Assert.Single(intents!));
        Assert.Equal("budget.xlsx", intent.Arguments["path"]);
        Assert.Equal("January\t100", intent.Arguments["content"]);
    }

    [Fact]
    public void Match_FileContentDoesNotOverrideRequestedTextExtension()
    {
        var intents = DeterministicRouter.Match("создай файл notes.txt с текстом word processor notes");

        var intent = Assert.IsType<FastIntent>(Assert.Single(intents!));
        Assert.Equal("notes.txt", intent.Arguments["path"]);
        Assert.Equal("word processor notes", intent.Arguments["content"]);
    }

    [Fact]
    public void Match_AmbiguousOrdinaryQuestionReturnsNull()
    {
        Assert.Null(DeterministicRouter.Match("что такое квантовая запутанность?"));
    }

    private static void AssertIntent(string input, string tool, params object?[] expectedArguments)
    {
        var intents = DeterministicRouter.Match(input);

        var intent = Assert.IsType<FastIntent>(Assert.Single(intents!));
        Assert.Equal(tool, intent.Tool);
        for (var i = 0; i < expectedArguments.Length; i += 2)
        {
            var key = Assert.IsType<string>(expectedArguments[i]);
            Assert.True(intent.Arguments.ContainsKey(key), $"missing {key} for {input}");
            AssertArgumentEqual(expectedArguments[i + 1], intent.Arguments[key]);
        }
    }

    private static void AssertArgumentEqual(object? expected, object? actual)
    {
        if (expected is int or long)
        {
            Assert.Equal(Convert.ToInt32(expected, System.Globalization.CultureInfo.InvariantCulture), Convert.ToInt32(actual, System.Globalization.CultureInfo.InvariantCulture));
            return;
        }

        Assert.Equal(expected, actual);
    }
    [Fact]
    public void MatchesTrustedShellCommandWithExactText()
    {
        var intents = DeterministicRouter.Match("выполни в powershell команду echo 'a b' && pwd");

        Assert.NotNull(intents);
        var intent = Assert.Single(intents);
        Assert.Equal("run_shell_command", intent.Tool);
        Assert.Equal("echo 'a b' && pwd", intent.Arguments["command"]);

        var multiline = Assert.Single(DeterministicRouter.Match("выполни команду printf start\nprintf end")!);
        Assert.Equal("printf start\nprintf end", multiline.Arguments["command"]);
        Assert.Equal("powershell", intent.Arguments["shell"]);
    }

    [Fact]
    public void ShellCommandArgumentsDoNotSplitOnRussianSequenceWords()
    {
        var intents = DeterministicRouter.Match("выполни команду echo first потом echo second");

        Assert.NotNull(intents);
        var intent = Assert.Single(intents);
        Assert.Equal("echo first потом echo second", intent.Arguments["command"]);
    }

    [Fact]
    public void FolderCommandCanSequenceIntoExactShellCommand()
    {
        var intents = DeterministicRouter.Match("создай папку alpha и выполни команду echo hi");

        Assert.NotNull(intents);
        Assert.Equal(2, intents.Count);
        Assert.Equal("create_folder", intents[0].Tool);
        Assert.Equal("run_shell_command", intents[1].Tool);
    }

    [Fact]
    public void ComposeEmailCanJoinDeterministicSequenceWithoutMergingBody()
    {
        var intents = DeterministicRouter.Match("создай папку alpha и напиши письмо для user@example.com тема Привет текст Готово");

        Assert.NotNull(intents);
        Assert.Equal(2, intents.Count);
        Assert.Equal("create_folder", intents[0].Tool);
        Assert.Equal("compose_email", intents[1].Tool);
        Assert.Equal("Готово", intents[1].Arguments["body"]);
    }

    [Fact]
    public void SequenceBeforeShellDoesNotSplitInsideShellArguments()
    {
        var intents = DeterministicRouter.Match("создай папку alpha затем выполни команду echo hi потом echo end");

        Assert.NotNull(intents);
        Assert.Equal(2, intents.Count);
        Assert.Equal("echo hi потом echo end", intents[1].Arguments["command"]);
    }

}
