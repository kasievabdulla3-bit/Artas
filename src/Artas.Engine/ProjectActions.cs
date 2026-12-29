using Artas.Core.Routing;

namespace Artas.Engine;

// Toolbar actions may use the regular operator only when its parser agrees on every target.
// Never send an ambiguous path to the model as an instruction.
internal static class ProjectActions
{
    internal static string Command(string action, string path, string value)
    {
        if (action == "shell")
        {
            if (string.IsNullOrWhiteSpace(value)) throw Unavailable();
            return Single("выполни в cmd команду " + value, "run_shell_command", ("shell", "cmd"), ("command", value));
        }
        CheckRelative(path);
        if (action == "rename") CheckRelative(value);
        return action switch
        {
            "file" => Single("создай файл " + path, "create_file", ("path", path), ("content", string.Empty)),
            "folder" => Single("создай папку " + path, "create_folder", ("path", path)),
            "rename" => Single("переименуй " + path + " в " + value, "move_path", ("source", path), ("destination", value)),
            "delete" => Single("удали " + path, "delete_path", ("path", path)),
            _ => throw Unavailable()
        };
    }

    internal static (string Path, bool Directory)? SimpleCreation(string text)
    {
        if (DeterministicRouter.Match(text) is not [var intent] ||
            intent.Tool is not ("create_file" or "create_folder") ||
            intent.Arguments.GetValueOrDefault("path") is not string path ||
            intent.Arguments.GetValueOrDefault("content") is not (null or "")) return null;
        var firstSegment = path.Split('/', '\\')[0].ToLowerInvariant();
        if (firstSegment is "рабочий стол" or "документы" or "загрузки" or "картинки")
        {
            return null;
        }

        try
        {
            CheckRelative(path);
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        return (path, intent.Tool == "create_folder");
    }

    private static void CheckRelative(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || path.Contains(':', StringComparison.Ordinal)
            || path.Any(char.IsControl) || path.Split('/', '\\').Any(x => x is ".." or "." or "" or ".artas"))
            throw Unavailable();
    }

    private static string Single(string text, string tool, params (string Key, string Value)[] required)
    {
        if (DeterministicRouter.Match(text) is not [var intent] || intent.Tool != tool ||
            required.Any(pair => !Equals(intent.Arguments.GetValueOrDefault(pair.Key), pair.Value)))
            throw Unavailable();
        return text;
    }

    private static InvalidOperationException Unavailable() =>
        new("Не удалось однозначно определить команду и её цель. Операция отменена.");
}
