namespace Artas.Core.Routing;

public static partial class DeterministicRouter
{
    private static IReadOnlyList<FastIntent>? MatchContextualWindowInputSequence(string text)
    {
        var parts = SplitSequence(text);
        if (parts.Count != 2)
        {
            return null;
        }

        var focus = MatchOne(parts[0]);
        if (focus?.Tool != "focus_window"
            || !focus.Arguments.TryGetValue("title", out var titleValue)
            || titleValue is not string windowTitle
            || windowTitle.Length == 0)
        {
            return null;
        }

        var action = parts[1].Trim();
        if (RxIsMatch(action, """\s+в\s+окне\s+"""))
        {
            return null;
        }

        var click = RxMatch(action, """^(?:нажми|кликни)(?:\s+на)?\s+(?:(правой|левой)\s+кнопкой\s+)?(?:по\s+)?(?:кнопку|кнопке|элемент|элементу|ссылку|ссылке|пункт(?:\s+меню)?)\s+(.+?)[.!]?$""");
        if (!click.Success)
        {
            return null;
        }

        var element = CleanArg(click.Groups[2].Value).Trim().Trim('"', '«', '»');
        if (element.Length == 0)
        {
            return null;
        }

        var button = click.Groups[1].Value.StartsWith("прав", StringComparison.OrdinalIgnoreCase) ? "right" : "left";
        return
        [
            focus,
            Intent("click_element", new Dictionary<string, object?> { ["element_name"] = element, ["window_title"] = windowTitle, ["button"] = button }, .9),
        ];
    }

    private static FastIntent? MatchWindowsAndApplications(string t, string low)
    {
        if (RxFullMatch(low, """(?:покажи\s+)?(?:список\s+)?(?:окна|окон)|что\s+(?:сейчас\s+)?открыто|какие\s+окна\s+открыты"""))
        {
            return Intent("list_windows", new Dictionary<string, object?>(), .96);
        }

        var match = RxMatch(t, """^(?:переключись\s+на|активируй|покажи)(?:\s+окно)?\s+(.+)$""");
        if (match.Success)
        {
            return Intent("focus_window", new Dictionary<string, object?> { ["title"] = CleanArg(match.Groups[1].Value) }, .95);
        }

        var snapMatch = RxMatch(t, """^(?:прижми|перемести|закрепи|поставь)\s+окно\s+(.+?)\s+(влево|вправо|слева|справа)$""");
        if (snapMatch.Success)
        {
            var snapTitle = CleanArg(snapMatch.Groups[1].Value);
            if (snapTitle.Length != 0)
            {
                return Intent("snap_active_window", new Dictionary<string, object?> { ["side"] = snapMatch.Groups[2].Value is "влево" or "слева" ? "left" : "right", ["title"] = snapTitle }, .95);
            }
        }

        if (RxFullMatch(low, """(?:закрепи|поставь|перемести)\s+(?:активное\s+|текущее\s+)?окно\s+(?:влево|слева)"""))
        {
            return Intent("snap_active_window", new Dictionary<string, object?> { ["side"] = "left" }, .97);
        }

        if (RxFullMatch(low, """(?:закрепи|поставь|перемести)\s+(?:активное\s+|текущее\s+)?окно\s+(?:вправо|справа)"""))
        {
            return Intent("snap_active_window", new Dictionary<string, object?> { ["side"] = "right" }, .97);
        }

        if (RxFullMatch(low, """(?:прижми\s+|перемести\s+)?(?:активное\s+|текущее\s+|это\s+)?окно\s+(?:влево|слева)|окно\s+(?:влево|слева)"""))
        {
            return Intent("snap_active_window", new Dictionary<string, object?> { ["side"] = "left" }, .94);
        }

        if (RxFullMatch(low, """(?:прижми\s+|перемести\s+)?(?:активное\s+|текущее\s+|это\s+)?окно\s+(?:вправо|справа)|окно\s+(?:вправо|справа)"""))
        {
            return Intent("snap_active_window", new Dictionary<string, object?> { ["side"] = "right" }, .94);
        }

        if (RxFullMatch(low, """(?:переключи|смени)\s+окно|следующее\s+окно"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "alt+tab", ["global"] = true }, .92);
        }

        if (RxFullMatch(low, """(?:разверни|верни)\s+все\s+окна"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "win+d", ["global"] = true }, .9);
        }

        if (RxFullMatch(low, """сверни\s+(?:все\s+)?окна|покажи\s+рабочий\s+стол"""))
        {
            return Intent("press_keys", new Dictionary<string, object?> { ["keys"] = "win+d", ["global"] = true }, .93);
        }

        if (RxFullMatch(low, """закрой\s+все\s+окна"""))
        {
            return Intent("close_all_windows", new Dictionary<string, object?>(), .96);
        }

        if (RxFullMatch(low, """закрой\s+(?:(?:активное|текущее|это)\s+)?окно|закрой\s+(?:это|это\s+приложение|приложение|программу)"""))
        {
            return Intent("close_window", new Dictionary<string, object?> { ["title"] = string.Empty }, .96);
        }

        match = RxMatch(t, """^закрой\s+окно\s+(.+)$""");
        if (match.Success)
        {
            return Intent("close_window", new Dictionary<string, object?> { ["title"] = CleanArg(match.Groups[1].Value) }, .94);
        }

        match = RxMatch(t, """^закрой\s+все\s+окна\s+(.+)$""");
        if (match.Success)
        {
            return Intent("close_window", new Dictionary<string, object?> { ["title"] = CleanArg(match.Groups[1].Value), ["application"] = true }, .94);
        }

        match = RxMatch(t, """^(?:закрой|выключи)\s+(?:приложение|программу|игру)\s+(.+)$""");
        if (match.Success)
        {
            return Intent("close_window", new Dictionary<string, object?> { ["title"] = CleanArg(match.Groups[1].Value), ["application"] = true }, .93);
        }

        match = RxMatch(t, """^(?:закрой|выключи)\s+(?!окно(?:\s|$)|все\s+окна(?:\s|$))(.+)$""");
        if (match.Success)
        {
            return Intent("close_window", new Dictionary<string, object?> { ["title"] = CleanArg(match.Groups[1].Value) }, .9);
        }

        match = RxMatch(t, """^сверни\s+(?:приложение|программу|игру)?\s*([^\s].*)$""");
        if (match.Success && !match.Groups[1].Value.StartsWith("окно ", StringComparison.OrdinalIgnoreCase) && !RxIsMatch(match.Groups[1].Value, """^(?:активное|текущее|это)?\s*окно$""") && !RxFullMatch(match.Groups[1].Value.ToLowerInvariant(), """это\s+приложение|это|приложение|программу"""))
        {
            var title = CleanArg(match.Groups[1].Value);
            var allWindows = title.StartsWith("все окна ", StringComparison.OrdinalIgnoreCase);
            if (allWindows)
            {
                title = CleanArg(title["все окна ".Length..]);
            }

            var arguments = new Dictionary<string, object?> { ["title"] = title };
            if (allWindows)
            {
                arguments["all_windows"] = true;
            }

            return Intent("minimize_active_window", arguments, .91);
        }

        if (RxFullMatch(low, """сверни\s+(?:(?:активное|текущее|это)\s+)?окно|сверни\s+(?:это\s+приложение|это|приложение|программу)"""))
        {
            return Intent("minimize_active_window", new Dictionary<string, object?>(), .97);
        }

        match = RxMatch(t, """^сверни\s+окно\s+(.+)$""");
        if (match.Success)
        {
            return Intent("minimize_active_window", new Dictionary<string, object?> { ["title"] = CleanArg(match.Groups[1].Value) }, .94);
        }

        if (RxFullMatch(low, """(?:разверни|сделай)(?:\s+окно)?\s+на\s+весь\s+экран|окно\s+на\s+весь\s+экран"""))
        {
            return Intent("maximize_active_window", new Dictionary<string, object?>(), .95);
        }

        if (RxFullMatch(low, """разверни\s+(?:(?:активное|текущее|это)\s+)?окно(?:\s+на\s+весь\s+экран)?|разверни\s+(?:это\s+приложение|это|приложение|программу)"""))
        {
            return Intent("maximize_active_window", new Dictionary<string, object?>(), .97);
        }

        match = RxMatch(t, """^разверни\s+(?:приложение|программу|игру)?\s*([^\s].*)$""");
        if (match.Success && !match.Groups[1].Value.StartsWith("окно ", StringComparison.OrdinalIgnoreCase) && !RxIsMatch(match.Groups[1].Value, """^(?:активное|текущее|это)?\s*окно(?:\s+на\s+весь\s+экран)?$""") && !RxIsMatch(match.Groups[1].Value, """^на\s+весь\s+экран$"""))
        {
            return Intent("maximize_active_window", new Dictionary<string, object?> { ["title"] = CleanArg(match.Groups[1].Value) }, .9);
        }

        match = RxMatch(t, """^разверни\s+окно\s+(.+?)(?:\s+на\s+весь\s+экран)?$""");
        if (match.Success)
        {
            return Intent("maximize_active_window", new Dictionary<string, object?> { ["title"] = CleanArg(match.Groups[1].Value) }, .94);
        }

        if (RxFullMatch(low, """восстанови\s+(?:(?:активное|текущее|это)\s+)?окно|восстанови\s+(?:это\s+приложение|это|приложение|программу)"""))
        {
            return Intent("restore_active_window", new Dictionary<string, object?>(), .97);
        }

        match = RxMatch(t, """^восстанови\s+(?:приложение|программу|игру)?\s*([^\s].*)$""");
        if (match.Success && !match.Groups[1].Value.StartsWith("окно ", StringComparison.OrdinalIgnoreCase) && !RxIsMatch(match.Groups[1].Value, """^(?:активное|текущее|это)?\s*окно$"""))
        {
            return Intent("restore_active_window", new Dictionary<string, object?> { ["title"] = CleanArg(match.Groups[1].Value) }, .9);
        }

        match = RxMatch(t, """^восстанови\s+окно\s+(.+)$""");
        if (match.Success)
        {
            return Intent("restore_active_window", new Dictionary<string, object?> { ["title"] = CleanArg(match.Groups[1].Value) }, .94);
        }

        return null;
    }
}
