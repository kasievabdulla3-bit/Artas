using System.Text;
using System.Text.Json;
using Artas.Core.Customization;
using Artas.Core.Paths;
using Artas.Core.Privacy;
using Artas.Core.Routing;
using Artas.Core.Security;
using Artas.Core.Tools;

using Artas.Execution.Orchestration;

namespace Artas.Execution.Customization;

public sealed class CustomCommandService : ICustomCommandService
{
    internal const int MaxStoreBytes = 256 * 1024;
    internal const int MaxCommands = 200;
    internal const int MaxTriggersPerCommand = 10;
    internal const int MaxActionsPerCommand = 5;
    internal const int MaxTriggerChars = 160;
    internal const int MaxReplyChars = 300;
    private static readonly JsonDocumentOptions DocumentOptions = new() { MaxDepth = 8, AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow };
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };
    private static readonly HashSet<string> AllowedTools = new(StringComparer.Ordinal)
    {
        "launch_app", "open_url", "open_folder", "open_file", "search_web", "fetch_webpage", "extract_webpage_contacts", "search_webpage_text", "analyze_table",
        "search_files", "search_folders", "search_text_in_files", "compare_folders", "compare_files", "read_text_file", "list_directory", "convert_document",
        "set_volume", "unmute_volume", "change_volume", "get_volume", "take_screenshot", "focus_window", "snap_active_window", "get_datetime",
        "get_system_info", "network_status", "list_processes", "get_battery_status", "minimize_active_window", "maximize_active_window", "restore_active_window",
    };

    private readonly IToolDispatcher _dispatcher;
    private readonly object _sync = new();
    private IReadOnlyList<CustomCommandDefinition> _commands = [];
    private string? _loadError;

    public CustomCommandService(string storePath, IToolDispatcher dispatcher)
    {
        if (string.IsNullOrWhiteSpace(storePath) || !Path.IsPathFullyQualified(storePath))
        {
            throw new ArgumentException("Custom command store path must be absolute.", nameof(storePath));
        }

        StorePath = storePath;
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public string StorePath { get; }

    public async Task<CustomCommandDocument> LoadEditableDocumentAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(StorePath))
            {
                return new CustomCommandDocument(false, ExampleJson(), 0, null, StorePath);
            }

            var info = new FileInfo(StorePath);
            if (info.Length > MaxStoreBytes)
            {
                return new CustomCommandDocument(true, string.Empty, 0, "Файл пользовательских команд слишком большой и не доверен.", StorePath);
            }

            var raw = await File.ReadAllTextAsync(StorePath, cancellationToken).ConfigureAwait(false);
            var valid = TryValidateText(raw, out var commands, out var error);
            return new CustomCommandDocument(true, raw, valid ? commands.Count : 0, valid ? null : error, StorePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return new CustomCommandDocument(File.Exists(StorePath), string.Empty, 0, "Файл пользовательских команд не удалось безопасно прочитать: " + ExternalTextSanitizer.SanitizeSingleLine(ex.Message, 180), StorePath);
        }
    }

    public async Task<CustomCommandSaveResult> SaveRawTextAsync(string rawText, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rawText);
        if (!TryValidateText(rawText, out var commands, out var error))
        {
            return new CustomCommandSaveResult(false, error!, 0);
        }

        try
        {
            var directory = Path.GetDirectoryName(StorePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempPath = StorePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var payload = JsonSerializer.Serialize(commands.Select(ToJsonModel).ToArray(), SerializerOptions);
                if (Encoding.UTF8.GetByteCount(payload) > MaxStoreBytes)
                {
                    return new CustomCommandSaveResult(false, "Пользовательские команды не сохранены: canonical JSON превышает безопасный предел " + MaxStoreBytes + " байт.", 0);
                }

                var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };

                await using (var stream = new FileStream(tempPath, options))
                await using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                {
                    await writer.WriteAsync(payload + "\n").WaitAsync(cancellationToken).ConfigureAwait(false);
                }

                File.Move(tempPath, StorePath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }

            return new CustomCommandSaveResult(true, "Сохранено пользовательских команд: " + commands.Count + ".", commands.Count);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new CustomCommandSaveResult(false, "Пользовательские команды не сохранены: существующий файл не был безопасно заменён. " + ExternalTextSanitizer.SanitizeSingleLine(ex.Message, 180), 0);
        }
    }

    public Task<CustomCommandExecutionResult> ExecuteAsync(CustomCommandDefinition command, string input, TrustedRoot? trustedRoot, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(command);
        var total = command.Actions.Count;
        var stepLines = new List<string>(total);
        var failureLines = new List<string>();
        var succeeded = 0;
        var confirmationSkipped = false;
        var cancelled = false;
        string? stopFailure = null;

        for (var index = 0; index < command.Actions.Count; index++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                stopFailure = "Выполнение остановлено пользователем на безопасной границе перед действием " + (index + 1) + "; это действие не запускалось.";
                break;
            }

            var action = command.Actions[index];
            var result = await _dispatcher.ExecuteAsync(
                new ToolExecutionRequest(new FastIntent(action.Tool, action.Arguments, .99, "custom_command"), trustedRoot, null, ToolExecutionOrigin.DirectUser),
                cancellationToken).ConfigureAwait(false);
            var line = FormatStepLine(action.Tool, result);
            stepLines.Add(line);
            if (result.Status == ToolExecutionStatus.Success)
            {
                succeeded++;
            }
            else
            {
                if (result.Status == ToolExecutionStatus.RequiresConfirmation)
                {
                    confirmationSkipped = true;
                    failureLines.Add(action.Tool + " требует отдельного exact confirmation и не выполняется из пользовательской команды; это не bypass approval.");
                }
                else if (result.Status == ToolExecutionStatus.Cancelled)
                {
                    cancelled = true;
                    failureLines.Add(line);
                }
                else
                {
                    failureLines.Add(line);
                }
            }

            if (result.Status != ToolExecutionStatus.Success)
            {
                break;
            }
        }

        var skipped = Math.Max(0, total - stepLines.Count);
        if (stopFailure is not null && !failureLines.Contains(stopFailure, StringComparer.Ordinal))
        {
            failureLines.Add(stopFailure);
        }

        var successfulRun = succeeded == total && failureLines.Count == 0 && !cancelled;
        string message;
        if (successfulRun)
        {
            message = command.Reply.Length != 0
                ? command.Reply
                : stepLines.Count == 0 ? "Выполнено." : string.Join('\n', stepLines);
        }
        else
        {
            var details = failureLines.Count == 0 ? "Пользовательская команда завершилась без подтверждённого результата." : string.Join('\n', failureLines);
            if (skipped != 0)
            {
                details += "\nПосле первой ошибки/подтверждения не запускались действий: " + skipped + ".";
            }

            message = (command.Reply.Length != 0 ? command.Reply + "\nНо:\n" : string.Empty) + details;
        }

        var status = cancelled
            ? CustomCommandExecutionStatus.Cancelled
            : successfulRun
                ? CustomCommandExecutionStatus.Completed
                : succeeded == 0 ? CustomCommandExecutionStatus.Blocked : CustomCommandExecutionStatus.PartiallyCompleted;
        return new CustomCommandExecutionResult(status, message, succeeded, total, confirmationSkipped);
    });

    internal static string NormalizeKey(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        foreach (var character in text.ToLowerInvariant())
        {
            var transliterated = character switch
            {
                'а' => "a",
                'б' => "b",
                'в' => "v",
                'г' => "g",
                'д' => "d",
                'е' or 'ё' => "e",
                'ж' => "zh",
                'з' => "z",
                'и' => "i",
                'й' => "y",
                'к' => "k",
                'л' => "l",
                'м' => "m",
                'н' => "n",
                'о' => "o",
                'п' => "p",
                'р' => "r",
                'с' => "s",
                'т' => "t",
                'у' => "u",
                'ф' => "f",
                'х' => "h",
                'ц' => "ts",
                'ч' => "ch",
                'ш' => "sh",
                'щ' => "sch",
                'ы' => "y",
                'э' => "e",
                'ю' => "yu",
                'я' => "ya",
                'ъ' or 'ь' => string.Empty,
                _ when character is >= 'a' and <= 'z' || character is >= '0' and <= '9' => character.ToString(),
                _ => string.Empty,
            };
            builder.Append(transliterated);
        }

        return builder.ToString();
    }

    internal static bool TryValidateText(string rawText, out IReadOnlyList<CustomCommandDefinition> commands, out string? error)
    {
        commands = [];
        error = null;
        if (Encoding.UTF8.GetByteCount(rawText) > MaxStoreBytes)
        {
            error = "Файл пользовательских команд превышает безопасный предел " + MaxStoreBytes + " байт.";
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(rawText, DocumentOptions);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array)
            {
                error = "Ожидается JSON-массив пользовательских команд.";
                return false;
            }

            if (root.GetArrayLength() > MaxCommands)
            {
                error = "Пользовательских команд должно быть не больше " + MaxCommands + ".";
                return false;
            }

            var parsed = new List<CustomCommandDefinition>();
            var normalizedOwners = new Dictionary<string, int>(StringComparer.Ordinal);
            var commandIndex = 0;
            foreach (var commandElement in root.EnumerateArray())
            {
                commandIndex++;
                if (!TryParseCommand(commandElement, commandIndex, out var command, out error))
                {
                    return false;
                }

                foreach (var trigger in command!.Triggers)
                {
                    var normalized = NormalizeKey(trigger);
                    if (normalizedOwners.TryGetValue(normalized, out var existing))
                    {
                        error = "Команда " + commandIndex + " дублирует normalized trigger из команды " + existing + "; ambiguous перехват запрещён.";
                        return false;
                    }

                    normalizedOwners[normalized] = commandIndex;
                }

                parsed.Add(command);
            }

            commands = parsed;
            return true;
        }
        catch (JsonException ex)
        {
            error = "JSON пользовательских команд некорректен: " + ExternalTextSanitizer.SanitizeSingleLine(ex.Message, 180);
            return false;
        }
    }

    private static bool TryParseCommand(JsonElement element, int commandIndex, out CustomCommandDefinition? command, out string? error)
    {
        command = null;
        error = null;
        if (element.ValueKind != JsonValueKind.Object || HasDuplicateProperties(element))
        {
            error = "Команда " + commandIndex + " должна быть объектом без duplicate keys.";
            return false;
        }

        if (!HasOnlyProperties(element, "triggers", "actions", "reply"))
        {
            error = "Команда " + commandIndex + " содержит неподдерживаемые поля; разрешены только triggers/actions/reply.";
            return false;
        }

        if (!element.TryGetProperty("triggers", out var triggersElement) || triggersElement.ValueKind != JsonValueKind.Array)
        {
            error = "Команда " + commandIndex + ": triggers должен быть массивом строк.";
            return false;
        }

        if (triggersElement.GetArrayLength() is 0 || triggersElement.GetArrayLength() > MaxTriggersPerCommand)
        {
            error = "Команда " + commandIndex + ": нужно 1–" + MaxTriggersPerCommand + " trigger phrases.";
            return false;
        }

        var triggers = new List<string>();
        foreach (var triggerElement in triggersElement.EnumerateArray())
        {
            if (triggerElement.ValueKind != JsonValueKind.String)
            {
                error = "Команда " + commandIndex + ": trigger должен быть строкой.";
                return false;
            }

            var trigger = (triggerElement.GetString() ?? string.Empty).Trim();
            if (trigger.Length == 0 || trigger.Length > MaxTriggerChars || trigger.Any(char.IsControl) || NormalizeKey(trigger).Length < 3)
            {
                error = "Команда " + commandIndex + ": trigger слишком короткий, длинный или содержит control characters.";
                return false;
            }

            if (PrivacyGateway.Scan(trigger).Count != 0)
            {
                error = "Команда " + commandIndex + ": trigger похож на секрет; секреты не сохраняются в пользовательских командах.";
                return false;
            }

            triggers.Add(trigger);
        }

        if (!element.TryGetProperty("actions", out var actionsElement) || actionsElement.ValueKind != JsonValueKind.Array || actionsElement.GetArrayLength() > MaxActionsPerCommand)
        {
            error = "Команда " + commandIndex + ": actions должен быть массивом не более " + MaxActionsPerCommand + " действий.";
            return false;
        }

        var actions = new List<CustomCommandAction>();
        var actionIndex = 0;
        foreach (var actionElement in actionsElement.EnumerateArray())
        {
            actionIndex++;
            if (!TryParseAction(actionElement, commandIndex, actionIndex, out var action, out error))
            {
                return false;
            }

            actions.Add(action!);
        }

        var reply = string.Empty;
        if (element.TryGetProperty("reply", out var replyElement))
        {
            if (replyElement.ValueKind != JsonValueKind.String)
            {
                error = "Команда " + commandIndex + ": reply должен быть строкой.";
                return false;
            }

            reply = (replyElement.GetString() ?? string.Empty).Trim();
            if (reply.Length > MaxReplyChars || reply.Any(char.IsControl) || PrivacyGateway.Scan(reply).Count != 0)
            {
                error = "Команда " + commandIndex + ": reply слишком длинный, содержит control characters или похож на секрет.";
                return false;
            }
        }

        command = new CustomCommandDefinition(triggers, actions, reply);
        return true;
    }

    private static bool TryParseAction(JsonElement element, int commandIndex, int actionIndex, out CustomCommandAction? action, out string? error)
    {
        action = null;
        error = null;
        var where = "команда " + commandIndex + ", действие " + actionIndex;
        if (element.ValueKind != JsonValueKind.Object || HasDuplicateProperties(element) || !HasOnlyProperties(element, "tool", "args"))
        {
            error = "В " + where + " действие должно быть объектом без duplicate keys и только с полями tool/args.";
            return false;
        }

        if (!element.TryGetProperty("tool", out var toolElement) || toolElement.ValueKind != JsonValueKind.String)
        {
            error = "В " + where + " tool должен быть строкой.";
            return false;
        }

        var tool = toolElement.GetString() ?? string.Empty;
        if (!AllowedTools.Contains(tool))
        {
            error = "Действие «" + tool + "» не разрешено в пользовательских командах.";
            return false;
        }

        var arguments = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (element.TryGetProperty("args", out var argsElement))
        {
            if (argsElement.ValueKind != JsonValueKind.Object || HasDuplicateProperties(argsElement))
            {
                error = "В " + where + " args должен быть объектом без duplicate keys.";
                return false;
            }

            foreach (var property in argsElement.EnumerateObject())
            {
                if (!TryConvertScalar(property.Value, out var value))
                {
                    error = "В " + where + " аргумент '" + property.Name + "' должен быть scalar string/number/boolean; nested JSON и null запрещены.";
                    return false;
                }

                if (value is string text && PrivacyGateway.Scan(text).Count != 0)
                {
                    error = "В " + where + " аргумент '" + property.Name + "' похож на секрет; секреты не сохраняются в пользовательских командах.";
                    return false;
                }

                arguments[property.Name] = value;
            }
        }

        if (!AutonomousToolArgumentSchemaCatalog.TryValidate(tool, arguments, out var schemaError))
        {
            error = "В " + where + " неверные аргументы: " + schemaError;
            return false;
        }

        action = new CustomCommandAction(tool, arguments);
        return true;
    }

    public CustomCommandDefinition? Match(string input)
    {
        var query = NormalizeKey(input);
        if (query.Length == 0)
        {
            return null;
        }

        IReadOnlyList<CustomCommandDefinition> commands;
        lock (_sync)
        {
            Reload();
            if (_loadError is not null)
            {
                return null;
            }

            commands = _commands;
        }

        CustomCommandDefinition? partial = null;
        foreach (var command in commands)
        {
            foreach (var trigger in command.Triggers)
            {
                var key = NormalizeKey(trigger);
                if (key.Length == 0)
                {
                    continue;
                }

                if (key == query)
                {
                    return command;
                }

                if (key.Length >= 6 && query.Contains(key, StringComparison.Ordinal) && partial is null)
                {
                    partial = command;
                }
            }
        }

        return partial;
    }

    private void Reload()
    {
        long length;
        try
        {
            if (!File.Exists(StorePath))
            {
                _commands = [];
                _loadError = null;
                return;
            }

            length = new FileInfo(StorePath).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _commands = [];
            _loadError = "custom command store is unreadable";
            return;
        }

        if (length > MaxStoreBytes)
        {
            _commands = [];
            _loadError = "custom command store is too large";
            return;
        }

        try
        {
            var raw = File.ReadAllText(StorePath);
            if (TryValidateText(raw, out var parsed, out var error))
            {
                _commands = parsed;
                _loadError = null;
            }
            else
            {
                _commands = [];
                _loadError = error;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _commands = [];
            _loadError = ex.Message;
        }
    }

    private static bool HasDuplicateProperties(JsonElement objectElement)
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (var property in objectElement.EnumerateObject())
        {
            if (!names.Add(property.Name))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasOnlyProperties(JsonElement objectElement, params string[] allowed)
    {
        foreach (var property in objectElement.EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryConvertScalar(JsonElement element, out object? value)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                value = element.GetString() ?? string.Empty;
                return true;
            case JsonValueKind.True:
                value = true;
                return true;
            case JsonValueKind.False:
                value = false;
                return true;
            case JsonValueKind.Number:
                if (element.TryGetInt32(out var intValue))
                {
                    value = intValue;
                    return true;
                }

                if (element.TryGetInt64(out var longValue))
                {
                    value = longValue;
                    return true;
                }

                value = null;
                return false;
            default:
                value = null;
                return false;
        }
    }

    private static string FormatStepLine(string tool, ToolExecutionResult result)
    {
        var detail = string.IsNullOrWhiteSpace(result.UserFacingDetail) ? string.Empty : " " + ExternalTextSanitizer.SanitizeSingleLine(result.UserFacingDetail, 500);
        return "[" + result.Status + "] " + tool + ": " + ExternalTextSanitizer.SanitizeSingleLine(result.Message, 700) + detail;
    }

    private static object ToJsonModel(CustomCommandDefinition command) => new
    {
        triggers = command.Triggers.ToArray(),
        actions = command.Actions.Select(action => new { tool = action.Tool, args = action.Arguments }).ToArray(),
        reply = command.Reply,
    };

    private static string ExampleJson() => """
        [
          {
            "triggers": ["пример статуса системы"],
            "actions": [
              { "tool": "get_system_info", "args": {} },
              { "tool": "get_battery_status", "args": {} }
            ],
            "reply": "Системная сводка готова."
          }
        ]
        """;
}
