namespace Artas.Core.Routing;

public static partial class DeterministicRouter
{
    private static FastIntent? MatchSystemAndInformation(string t, string low)
    {
        var screen = RxMatch(low, """^(переведи|перевести|проанализируй|объясни|разбери)(?:\s+мне)?(?:\s+(?:текст|что написано)\s+(?:с|на))?\s+(?:весь\s+)?(?:экран[ае]?|активное окно|активного окна|активном окне)(?:\s+на\s+(русский|английский|немецкий|французский|испанский|китайский)(?:\s+язык)?)?[.!?]*$""");
        if (screen.Success)
        {
            var operation = screen.Groups[1].Value.StartsWith("перев", StringComparison.Ordinal) ? "translate" : "analyze";
            return Intent("describe_screen", new Dictionary<string,object?> { ["operation"] = operation,
                ["language"] = screen.Groups[2].Success ? screen.Groups[2].Value : "русский" }, .98);
        }

        var match = RxMatch(t, """^(?:выполни|запусти)\s+(?:в\s+(powershell|pwsh|cmd)\s+)?(?:команду|терминальную\s+команду)\s+([\s\S]+)$""");
        if (match.Success)
        {
            return Intent("run_shell_command", new Dictionary<string, object?> { ["command"] = match.Groups[2].Value, ["shell"] = match.Groups[1].Success ? match.Groups[1].Value : "cmd" }, .97);
        }

        match = RxMatch(t, """^(?:(?:произнеси|озвучь)(?:\s+голосом)?|скажи\s+голосом)\s+(.{1,500})$""");
        if (match.Success)
        {
            return Intent("speak_text", new Dictionary<string, object?> { ["text"] = match.Groups[1].Value.Trim() }, .97);
        }

        if (RxFullMatch(low, """(?:что(?:\s+сейчас)?\s+на\s+экране|что\s+(?:в\s+активном\s+окне|написано\s+на\s+экране|за\s+окно\s+активно)|что\s+открыто(?:\s+на\s+экране)?|покажи\s+что\s+на\s+экране|прочитай\s+(?:экран|текст\s+на\s+экране)|покажи\s+активное\s+окно|опиши\s+(?:экран|активное\s+окно))\??"""))
        {
            return Intent("describe_screen", new Dictionary<string, object?>(), .98);
        }

        if (RxFullMatch(low, """(?:(?:сделай|сними|создай|сфоткай|сфотографируй)\s+)?(?:скриншот(?:\s+экрана)?|скрин(?:\s+экрана)?|фото\s+экрана|снимок\s+экрана)|(?:сфоткай|сфотографируй|сними)\s+экран"""))
        {
            return Intent("take_screenshot", new Dictionary<string, object?>(), .99);
        }

        var wait = RxMatch(t, """^(?:подожди|жди|wait)\s+(\d{1,2})\s*(?:секунд[уы]?|сек\.?|seconds?|s)?[.!]?$""");
        if (wait.Success && int.TryParse(wait.Groups[1].Value, out var waitSeconds) && waitSeconds is >= 1 and <= 60)
        {
            return Intent("wait", new Dictionary<string, object?> { ["milliseconds"] = waitSeconds * 1000 }, .95);
        }

        match = RxMatch(low, """^(?:(?:включи\s+)?(?:live|лайв)[ -]+режим|управляй\s+(?:экраном|мышью|мышкой)|возьми\s+управление\s+экраном)(?:\s+на\s+([0-9]{1,6})\s+(секунд(?:у|ы)?|минут(?:у|ы)?))?[.!]?$""");
        if (match.Success)
        {
            var args = new Dictionary<string, object?> { ["enabled"] = true };
            if (int.TryParse(match.Groups[1].Value, out var duration))
                args["seconds"] = duration * (match.Groups[2].Value.StartsWith("мин", StringComparison.Ordinal) ? 60 : 1);
            return Intent("set_live_mode", args, .96);
        }

        if (RxFullMatch(low, """закрой\s+(?:текущую\s+)?вкладку(?:\s+браузера)?"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "ctrl+w" }, .93);
        }

        if (RxFullMatch(low, """(?:открой\s+)?новая\s+вкладка(?:\s+браузера)?|открой\s+новую\s+вкладку(?:\s+браузера)?"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "ctrl+t" }, .93);
        }

        if (RxFullMatch(low, """(?:обнови|перезагрузи)\s+(?:страницу|вкладку)"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "ctrl+r" }, .93);
        }
        if (RxFullMatch(low, """(?:следующая|следующую)\s+вкладк\w*(?:\s+браузера)?|переключись\s+на\s+следующую\s+вкладку"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "ctrl+tab" }, .93);
        }

        if (RxFullMatch(low, """(?:предыдущая|предыдущую)\s+вкладк\w*(?:\s+браузера)?|переключись\s+на\s+предыдущую\s+вкладку"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "ctrl+shift+tab" }, .93);
        }

        if (RxFullMatch(low, """назад|вернись\s+назад|перейди\s+назад|страницу\s+назад"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "alt+left" }, .88);
        }

        if (RxFullMatch(low, """вперед|вперёд|перейди\s+вперед|перейди\s+вперёд|страницу\s+вперед|страницу\s+вперёд"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "alt+right" }, .88);
        }

        if (RxFullMatch(low, """увеличь\s+масштаб(?:\s+(?:страницы|вкладки|браузера))?|приблизь(?:\s+страницу)?"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "ctrl+plus" }, .9);
        }

        if (RxFullMatch(low, """уменьши\s+масштаб(?:\s+(?:страницы|вкладки|браузера))?|отдали(?:\s+страницу)?"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "ctrl+minus" }, .9);
        }

        if (RxFullMatch(low, """(?:сбрось|верни)\s+масштаб|обычный\s+масштаб"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "ctrl+0" }, .9);
        }

        if (RxFullMatch(low, """(?:открой|покажи)\s+историю\s+(?:браузера|просмотров)"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "ctrl+h" }, .9);
        }

        if (RxFullMatch(low, """(?:открой|покажи)\s+загрузки\s+браузера"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "ctrl+j" }, .9);
        }


        if (RxFullMatch(low, """(?:назад|вернись\s+назад)\s+в\s+браузере|вернись\s+на\s+предыдущую\s+страницу"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "alt+left" }, .93);
        }

        if (RxFullMatch(low, """(?:вперед|вперёд)\s+в\s+браузере|перейди\s+(?:вперед|вперёд)\s+в\s+браузере|перейди\s+на\s+следующую\s+страницу"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "alt+right" }, .93);
        }

        if (RxFullMatch(low, """покажи\s+рабочий\s+стол"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "win+d", ["global"] = true }, .95);
        }

        if (RxFullMatch(low, """(?:очисти|опустоши)\s+корзину(?:\s+windows)?"""))
        {
            return Intent("empty_recycle_bin", new Dictionary<string, object?>(), .96);
        }

        if (RxFullMatch(low, """отмени\s+(?:выключение|перезагрузку|отключение)"""))
        {
            return Intent("power_control", new Dictionary<string, object?> { ["action"] = "cancel" }, .96);
        }

        var powerDelay = RxMatch(low, """^(?:выключи|отключи)\s+(?:компьютер|пк|ноутбук|систему)(?:\s+через\s+(?:(\d{1,5})\s+)?(секунд(?:у|ы)?|минут(?:у|ы)?|час(?:а|ов)?))?$""");
        if (powerDelay.Success)
        {
            var shutdownArguments = new Dictionary<string, object?> { ["action"] = "shutdown" };
            AddPowerDelay(shutdownArguments, powerDelay);
            return Intent("power_control", shutdownArguments, .97);
        }

        powerDelay = RxMatch(low, """^(?:перезагрузи|перезапусти)\s+(?:компьютер|пк|ноутбук|систему)(?:\s+через\s+(?:(\d{1,5})\s+)?(секунд(?:у|ы)?|минут(?:у|ы)?|час(?:а|ов)?))?$""");
        if (powerDelay.Success)
        {
            var restartArguments = new Dictionary<string, object?> { ["action"] = "restart" };
            AddPowerDelay(restartArguments, powerDelay);
            return Intent("power_control", restartArguments, .97);
        }

        if (RxFullMatch(low, """выйди\s+из\s+(?:системы|уч[её]тной\s+записи|аккаунта)"""))
        {
            return Intent("power_control", new Dictionary<string, object?> { ["action"] = "signout" }, .96);
        }

        if (RxFullMatch(low, """заблокируй\s+(?:компьютер|пк|ноутбук|экран)|блокировка\s+экрана"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "win+l", ["global"] = true }, .95);
        }

        if (RxFullMatch(low, """(?:выключи|отключи)\s+(?:live|лайв)[ -]+режим|выйди\s+из\s+(?:live|лайв)[ -]+режима|отпусти\s+управление\s+экраном|перестань\s+управлять\s+(?:мышью|мышкой|экраном)"""))
        {
            return Intent("set_live_mode", new Dictionary<string, object?> { ["enabled"] = false }, .96);
        }

        var operate = RxMatch(t, """^(?:выполни|сделай)\s+на\s+экране\s*:?\s*(.+)$""");
        if (!operate.Success)
        {
            operate = RxMatch(t, """^управляй\s+экраном\s+(?:чтобы\s+|и\s+)?(.+)$""");
        }

        if (!operate.Success)
        {
            operate = RxMatch(t, """^управляй\s+(?:компьютером|мышью|курсором)\s+(?:чтобы\s+|и\s+)?(.+)$""");
        }

        if (!operate.Success)
        {
            operate = RxMatch(t, """^live\s+режим\s*[:,]?\s*(?:выполни|сделай)?\s*(.{3,})$""");
        }

        if (operate.Success && CleanArg(operate.Groups[1].Value).Length >= 3)
        {
            return Intent("operate_screen", new Dictionary<string, object?> { ["goal"] = CleanArg(operate.Groups[1].Value), ["max_steps"] = 10 }, .94);
        }

        var watch = RxMatch(t, """^(?:(?:следи|наблюдай)\s+за\s+экраном|смотри\s+экран)(?:\s+(\d{1,3})\s+секунд)?[.!]?$""");
        if (watch.Success)
        {
            var seconds = watch.Groups[1].Success ? watch.Groups[1].Value : "30";
            return Intent("watch_screen", new Dictionary<string, object?> { ["duration_seconds"] = seconds }, .95);
        }


        var sizeMatch = RxMatch(t, """^(?:сколько\s+места\s+занимает|сколько\s+весит|какой\s+размер\s+у)\s+(?:(?:файл|файла|папка|папки|каталог|каталога)\s+)?(.+?)\??$""");
        if (sizeMatch.Success)
        {
            return Intent("get_path_size", new Dictionary<string, object?> { ["path"] = sizeMatch.Groups[1].Value.Trim().Trim('"', '«', '»') }, .94);
        }

        var diskSpace = RxMatch(low, """^сколько\s+(?:(?:свободного\s+)?места\s+(?:осталось\s+)?|свободно(?:\s+места)?\s+)на\s+диске(?:\s+([a-z]))?\??$""");
        if (diskSpace.Success)
        {
            var arguments = new Dictionary<string, object?>();
            if (diskSpace.Groups[1].Success)
            {
                arguments["drive"] = diskSpace.Groups[1].Value.ToUpperInvariant();
            }

            return Intent("get_system_info", arguments, .98);
        }

        if (RxIsMatch(low, """(?:информаци\w+|характеристик\w+|сведени\w+) о системе|покажи (?:железо|систему)|что у меня за (?:компьютер|пк)|какая у меня система|сколько\s+(?:у\s+меня\s+)?(?:оперативной\s+)?памяти|покажи\s+память\s+компьютера|(?:какой\s+у\s+меня\s+процессор|какой\s+процессор|какая\s+(?:у\s+меня\s+)?видеокарта)"""))
        {
            return Intent("get_system_info", new Dictionary<string, object?>(), .98);
        }

        if (RxIsMatch(low, """какой\s+(?:(?:у\s+меня\s+)?(?:мой\s+)?)?ip(?:\s+адрес)?|покажи\s+ip|проверь\s+(?:интернет|сеть)|(?:есть|работает)\s+ли\s+интернет|почему\s+не\s+работает\s+интернет|диагностик\w+\s+сети|какая\s+сеть"""))
        {
            return Intent("network_status", new Dictionary<string, object?>(), .97);
        }

        if (RxIsMatch(low, """что\s+ты\s+помнишь|покажи\s+(?:локальную\s+)?память|(?:какие\s+)?факты\s+ты\s+запомнил"""))
        {
            return Intent("recall_memory", new Dictionary<string, object?>(), .98);
        }

        if (RxFullMatch(low, """(?:очисти|полностью\s+очисти)\s+(?:локальную\s+)?память|забудь\s+(?:всю\s+память|вс[её])"""))
        {
            return Intent("clear_memory", new Dictionary<string, object?>(), .98);
        }

        match = RxMatch(t, """^запомни(?:,)?\s+что\s+(.{2,80}?)\s+(?:это|равно)\s+(.{1,300})$""");
        if (!match.Success)
        {
            match = RxMatch(t, """^запомни(?:,)?\s+([^\n:—]{2,80}?)\s*[:—]\s*(.{1,300})$""");
        }

        if (match.Success)
        {
            return Intent("remember_fact", new Dictionary<string, object?> { ["key"] = match.Groups[1].Value.Trim(), ["value"] = match.Groups[2].Value.Trim() }, .97);
        }

        match = RxMatch(t, """^запомни(?:\s+что)?\s+(.{3,300})$""");
        if (match.Success)
        {
            var fact = match.Groups[1].Value.Trim().Trim('.');
            return Intent("remember_fact", new Dictionary<string, object?> { ["key"] = fact[..Math.Min(80, fact.Length)], ["value"] = fact }, .95);
        }

        match = RxMatch(t, """^забудь\s+(?:про\s+|факт\s+)?(.{1,80})$""");
        if (match.Success)
        {
            return Intent("forget_fact", new Dictionary<string, object?> { ["key"] = match.Groups[1].Value.Trim() }, .96);
        }

        if (RxIsMatch(low, """(?:что|чем)\s+ты\s+(?:недавно\s+)?(?:делал|занимался)|покажи\s+историю\s+(?:задач|автономных задач)|(?:история|журнал)\s+автономных\s+задач"""))
        {
            return Intent("get_task_history", new Dictionary<string, object?> { ["limit"] = 5 }, .95);
        }

        if (RxIsMatch(low, """обнови(?:ть)? список (?:программ|приложений|игр)|пересканируй (?:пк|компьютер|приложения)"""))
        {
            return Intent("rescan_apps", new Dictionary<string, object?>(), .98);
        }

        if (RxFullMatch(low, """(?:выключи|убери|отключи|заглуши)\s+звук(?:\s+полностью)?"""))
        {
            return Intent("set_volume", new Dictionary<string, object?> { ["level"] = 0 }, .98);
        }

        if (RxFullMatch(low, """(?:включи|верни|восстанови)\s+звук(?:\s+обратно)?|сними\s+mute"""))
        {
            return Intent("unmute_volume", new Dictionary<string, object?>(), .98);
        }
        if (RxFullMatch(low, """(?:поставь(?:\s+музыку|\s+трек|\s+воспроизведение)?(?:\s+на\s+паузу)?|пауза|продолжи(?:\s+музыку|\s+трек|\s+воспроизведение)?|включи\s+(?:паузу|музыку|трек|воспроизведение))"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "media_play_pause", ["global"] = true }, .9);
        }

        if (RxFullMatch(low, """(?:включи\s+следующий\s+трек|следующий\s+трек|следующий)"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "media_next", ["global"] = true }, .9);
        }

        if (RxFullMatch(low, """(?:включи\s+предыдущий\s+трек|предыдущий\s+трек|предыдущий)"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "media_previous", ["global"] = true }, .9);
        }
        if (RxFullMatch(low, """(?:останови\s+(?:музыку|трек|воспроизведение)|стоп\s+(?:музыка|трек|воспроизведение)|останови\s+плеер)"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "media_stop", ["global"] = true }, .91);
        }

        if (RxFullMatch(low, """выключи\s+(?:музыку|звук\s+музыки|воспроизведение)"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "media_play_pause", ["global"] = true }, .9);
        }



        match = RxMatch(low, """^(?:увеличь|прибавь|сделай громче)(?:\s*(?:громкость|звук))?(?:\s*на)?\s*(\d{1,2})?(?:\s*процент\w*)?$""");
        if (match.Success)
        {
            return Intent("change_volume", new Dictionary<string, object?> { ["delta"] = ParseInt(match.Groups[1].Value, 10) }, .97);
        }

        match = RxMatch(low, """^(?:уменьши|убавь|сделай тише)(?:\s*(?:громкость|звук))?(?:\s*на)?\s*(\d{1,2})?(?:\s*процент\w*)?$""");
        if (match.Success)
        {
            return Intent("change_volume", new Dictionary<string, object?> { ["delta"] = -ParseInt(match.Groups[1].Value, 10) }, .97);
        }

        match = RxMatch(low, """(?:поставь|установи|сделай)?\s*(?:громкость|звук)\s*(?:на)?\s*(\d{1,3})(?:\s*процент\w*)?""");
        if (match.Success)
        {
            return Intent("set_volume", new Dictionary<string, object?> { ["level"] = Math.Clamp(ParseInt(match.Groups[1].Value, 0), 0, 100) }, .99);
        }

        if (RxFullMatch(low, """(?:(?:какой|сколько|покажи|назови)\s*)?(?:текущий\s*)?(?:заряд|уровень заряда|процент)\s*батареи\??|(?:покажи|проверь)\s*батарею|сколько\s+заряд(?:а|ки)(?:\s+батареи)?\??|какой\s+заряд\??|покажи\s+уровень\s+заряда\??"""))
        {
            return Intent("get_battery_status", new Dictionary<string, object?>(), .97);
        }

        if (RxIsMatch(low, """(?:какие|покажи|список)\s+процесс\w*|что\s+(?:сильно\s+)?(?:грузит|нагружает|жр[её]т)\s+(?:компьютер|пк|память|cpu|процессор)|кто\s+(?:грузит|нагружает|жр[её]т)\s+(?:память|cpu|процессор)"""))
        {
            return Intent("list_processes", new Dictionary<string, object?> { ["limit"] = 10 }, .96);
        }

        if (RxFullMatch(low, """(?:какая|узнай|покажи)?\s*(?:текущая\s*)?громкость(?:\s*сейчас)?\??"""))
        {
            return Intent("get_volume", new Dictionary<string, object?>(), .97);
        }

        if (RxFullMatch(low, """(?:что|покажи что|прочитай|покажи)?\s*(?:сейчас\s*)?(?:в\s*)?буфер(?:е)?(?:\s*обмена)?\??|что\s+в\s+буфере\s+обмена\??"""))
        {
            return Intent("get_clipboard", new Dictionary<string, object?>(), .97);
        }

        if (RxFullMatch(low, """(?:который\s+час|сколько\s+(?:сейчас\s+)?времени|(?:какое|назови|покажи)?\s*(?:(?:текущее|сейчас)\s*)?время(?:\s*сейчас)?)\??"""))
        {
            return Intent("get_datetime", new Dictionary<string, object?> { ["kind"] = "time" }, .99);
        }

        if (RxFullMatch(low, """(?:какая|какое|назови|покажи)?\s*(?:завтрашняя\s+)?(?:дата|число)\s*завтра|какая\s+завтра(?:\s+будет)?\s+(?:дата|число)|какой\s+завтра\s+день\??"""))
        {
            return Intent("get_datetime", new Dictionary<string, object?> { ["kind"] = "tomorrow" }, .98);
        }

        if (RxFullMatch(low, """(?:какая|какое|назови|покажи)?\s*(?:вчерашняя\s+)?(?:дата|число)\s*вчера|какая\s+вчера(?:\s+была)?\s+(?:дата|число)|какой\s+вчера\s+день\??"""))
        {
            return Intent("get_datetime", new Dictionary<string, object?> { ["kind"] = "yesterday" }, .97);
        }

        if (RxFullMatch(low, """(?:какая|какое|назови|покажи)?\s*(?:сегодняшняя\s+|сегодня\s+)?(?:дата|число)(?:\s*сегодня)?|какой\s+сегодня\s+день\??"""))
        {
            return Intent("get_datetime", new Dictionary<string, object?> { ["kind"] = "date" }, .98);
        }

        match = RxMatch(t, """^(?:прочитай|прочти|загрузи|получи)\s+(?:текст\s+)?(?:веб[-\s]?страницу|страницу|сайт)\s+(\S+)$""");
        if (match.Success)
        {
            var url = CleanArg(match.Groups[1].Value).Trim(UrlTrimChars);
            if (url.Length != 0)
            {
                return Intent("fetch_webpage", new Dictionary<string, object?> { ["url"] = url, ["max_chars"] = 12000 }, .94);
            }
        }

        return null;
    }

    private static void AddPowerDelay(Dictionary<string, object?> arguments, System.Text.RegularExpressions.Match match)
    {
        if (!match.Groups[2].Success)
        {
            return;
        }

        var amount = match.Groups[1].Success && int.TryParse(match.Groups[1].Value, out var requested) ? requested : 1;
        var unit = match.Groups[2].Value;
        var multiplier = unit.StartsWith("час", StringComparison.Ordinal) ? 3600 : unit.StartsWith("минут", StringComparison.Ordinal) ? 60 : 1;
        arguments["delay_seconds"] = Math.Clamp(amount * multiplier, 0, 86400);
    }

    private static int ParseInt(string value, int fallback) =>
        int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : fallback;
}
