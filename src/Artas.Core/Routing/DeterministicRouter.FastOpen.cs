namespace Artas.Core.Routing;

public static partial class DeterministicRouter
{
    private static FastIntent? MatchLaunchAndOpenFastPath(string t, string low)
    {
        var match = RxMatch(t, """^открой\s+[\"«]?(.+\.[A-Za-z0-9]{1,10})[\"»]?$""");
        if (match.Success && RegexFor("""\.(?:exe|lnk)$""").IsMatch(CleanArg(match.Groups[1].Value)))
        {
            return Intent("launch_app", new Dictionary<string, object?> { ["name"] = CleanArg(match.Groups[1].Value) }, .95);
        }

        if (match.Success && HasOpenableLocalFileExtension(match.Groups[1].Value))
        {
            var directFileTarget = RegexFor("""^(?:файл|документ|картинку|изображение|фото|видео|архив|презентацию|таблицу)\s+""").Replace(CleanArg(match.Groups[1].Value), string.Empty);
            return Intent("open_file", new Dictionary<string, object?> { ["path"] = LocatedExistingPath(directFileTarget) }, .94);
        }

        match = RxMatch(t, """^открой\s+диск\s+([A-Za-z])[:]?$""");
        if (match.Success)
        {
            return Intent("open_folder", new Dictionary<string, object?> { ["path"] = match.Groups[1].Value.ToUpperInvariant() + ":/" }, .96);
        }

        if (RxFullMatch(low, """(?:открой|запусти)\s+paint\.net"""))
        {
            return Intent("launch_app", new Dictionary<string, object?> { ["name"] = "paint.net" }, .96);
        }

        match = RxMatch(t, """^(?:открой|перейди(?:\s+(?:по|на))?|зайди(?:\s+на)?)\s+(?:сайт|ссылку|url)?\s*((?:https?://)?[\w.-]+\.[a-zа-я]{2,}(?:/\S*)?)$""");
        if (match.Success)
        {
            return Intent("open_url", new Dictionary<string, object?> { ["url"] = match.Groups[1].Value }, .98);
        }

        match = RxMatch(t, """^запусти\s+сайт\s*((?:https?://)?[\w.-]+\.[a-zа-я]{2,}(?:/\S*)?)$""");
        if (match.Success)
        {
            return Intent("open_url", new Dictionary<string, object?> { ["url"] = match.Groups[1].Value }, .96);
        }

        var site = low switch
        {
            "открой ютуб" or "открой youtube" or "запусти ютуб" or "запусти youtube" or "зайди на ютуб" or "зайди на youtube" => "youtube.com",
            "открой гугл" or "открой google" or "зайди на гугл" or "зайди на google" => "google.com",
            "открой github" or "открой гитхаб" => "github.com",
            "открой gmail" or "открой почту" => "mail.google.com",
            "открой pinterest" or "открой пинтерест" => "pinterest.com",
            "открой вк" or "открой vk" or "зайди во вк" or "зайди в вк" => "vk.com",
            "открой яндекс" or "зайди на яндекс" => "ya.ru",
            "открой mail ru" or "открой мейл" => "mail.ru",
            "открой телеграм веб" or "открой telegram web" => "web.telegram.org",
            "открой twitch" or "открой твич" => "twitch.tv",
            _ => null,
        };
        if (site is not null)
        {
            return Intent("open_url", new Dictionary<string, object?> { ["url"] = site }, .97);
        }

        if (RxFullMatch(low, """(?:открой|покажи)\s+(?:(?:мои|мой|моя)\s+)?(рабочий стол|документы|загрузки|картинки|изображения|видео|музыку)"""))
        {
            var folder = RxMatch(low, """(?:открой|покажи)\s+(?:(?:мои|мой|моя)\s+)?(рабочий стол|документы|загрузки|картинки|изображения|видео|музыку)""").Groups[1].Value;
            return Intent("open_folder", new Dictionary<string, object?> { ["path"] = folder }, .98);
        }

        match = RxMatch(t, """^открой\s+папку\s+(.+)$""");
        if (match.Success)
        {
            return Intent("open_folder", new Dictionary<string, object?> { ["path"] = LocatedPath(match.Groups[1].Value) }, .97);
        }

        match = RxMatch(t, """^открой\s+файл\s+(.+)$""");
        if (match.Success)
        {
            return Intent("open_file", new Dictionary<string, object?> { ["path"] = LocatedExistingPath(CleanArg(match.Groups[1].Value)) }, .97);
        }

        if (RxFullMatch(low, """открой\s+последний\s+(?:скриншот|снимок\s+экрана)"""))
        {
            return Intent("open_latest_screenshot", new Dictionary<string, object?>(), .96);
        }

        if (RxFullMatch(low, """открой\s+последнюю\s+презентацию"""))
        {
            return Intent("open_latest_presentation", new Dictionary<string, object?>(), .96);
        }

        match = RxMatch(t, """^открой\s+(?:powerpoint\s+)?презентацию\s+(?:(?:про|о|об|на\s+тему)\s+)?(.+?)\s+в\s+папке\s+(.+?)$""");
        if (match.Success)
        {
            var topicInFolder = CleanArg(match.Groups[1].Value).Trim('"', '«', '»');
            var presentationFolder = LocatedPath(CleanArg(match.Groups[2].Value));
            if (topicInFolder.Length is >= 2 and <= 120 && !topicInFolder.Any(char.IsControl) && presentationFolder.Length != 0)
            {
                return Intent("open_file", new Dictionary<string, object?> { ["path"] = SanitizeRelativeWindowsPath(presentationFolder + "/презентация - " + PresentationFileStem(topicInFolder) + ".pptx") }, .91);
            }
        }

        match = RxMatch(t, """^открой\s+(?:powerpoint\s+)?презентацию\s+(?:(?:про|о|об|на\s+тему)\s+)?(.+)$""");
        if (match.Success)
        {
            var topic = CleanArg(match.Groups[1].Value).Trim('"', '«', '»');
            if (topic.Length is >= 2 and <= 120 && !topic.Any(char.IsControl))
            {
                return Intent("open_file", new Dictionary<string, object?> { ["path"] = "презентация - " + PresentationFileStem(topic) + ".pptx" }, .9);
            }
        }

        match = RxMatch(t, """^(?:запусти|включи|старт)\s+(?:(?:игру|приложение|программу)\s+)?(.+)$""");
        if (match.Success)
        {
            var applicationName = CleanArg(match.Groups[1].Value);
            if (applicationName.StartsWith("браузер ", StringComparison.OrdinalIgnoreCase) && applicationName.Length > "браузер ".Length)
            {
                applicationName = applicationName["браузер ".Length..].Trim();
            }

            if (applicationName.Length >= 2 && applicationName.ToLowerInvariant() is not ("игра" or "игру" or "приложение" or "программа" or "программу"))
            {
                return Intent("launch_app", new Dictionary<string, object?> { ["name"] = applicationName }, .95);
            }
        }

        match = RxMatch(t, """^открой\s+(?!папку\b|файл\b|сайт\b|ссылку\b|url\b|е[её]\b|его\b|этот\s+файл\b|эту\s+папку\b)(.+)$""");
        if (match.Success && CleanArg(match.Groups[1].Value).Length >= 2 && !t.Contains('?'))
        {
            var openedApplicationName = CleanArg(match.Groups[1].Value);
            if (openedApplicationName.StartsWith("браузер ", StringComparison.OrdinalIgnoreCase) && openedApplicationName.Length > "браузер ".Length)
            {
                openedApplicationName = openedApplicationName["браузер ".Length..].Trim();
            }

            return Intent("launch_app", new Dictionary<string, object?> { ["name"] = openedApplicationName }, .82);
        }

        return null;
    }

    private static readonly string[] OpenableLocalFileExtensions =
    [
        ".txt", ".md", ".docx", ".doc", ".xlsx", ".xls", ".pptx", ".ppt", ".pdf", ".csv", ".json", ".rtf", ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".svg", ".webp", ".mp3", ".mp4", ".wav", ".mov", ".avi", ".mkv", ".zip", ".rar", ".7z", ".html", ".htm", ".xml", ".ini", ".log", ".yaml", ".yml", ".py", ".cs", ".js", ".ts"
    ];

    private static bool HasOpenableLocalFileExtension(string value)
    {
        var path = CleanArg(value).Trim('"', '«', '»');
        return OpenableLocalFileExtensions.Any(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
    }
}
