using System.Collections.Immutable;

namespace Artas.Execution.Orchestration;

internal static class AutonomousToolArgumentSchemaCatalog
{
    private enum ArgumentKind
    {
        String,
        Integer,
        Boolean,
    }

    private sealed record ArgumentSpec(string Name, ArgumentKind Kind, bool Required, int MaxLength = 1000, bool AllowsControlCharacters = false, bool AllowsEmpty = false, string[]? AllowedValues = null, int? MinValue = null, int? MaxValue = null, int? MinLength = null, string? AllowedControlCharacters = null)
    {
        public string PromptToken => Name + (Required ? string.Empty : "?");
    }

    private sealed record ToolSchema(params ArgumentSpec[] Arguments)
    {
        public static string Signature(IReadOnlyDictionary<string, ArgumentSpec> arguments) =>
            arguments.Count == 0
                ? "{}"
                : "{" + string.Join(", ", arguments.Values.Select(argument => argument.PromptToken + PromptType(argument))) + "}";

        private static string PromptType(ArgumentSpec argument)
        {
            if (argument.AllowedValues is not null)
            {
                return ":(" + string.Join('|', argument.AllowedValues) + ")";
            }

            return argument.Kind switch
            {
                ArgumentKind.Integer => ":int",
                ArgumentKind.Boolean => ":bool",
                _ => string.Empty,
            };
        }
    }

    private static ArgumentSpec String(string name, bool required = true, int maxLength = 1000, bool allowsControlCharacters = false, bool allowsEmpty = false, string[]? allowedValues = null, int? minLength = null, string? allowedControlCharacters = null) =>
        new(name, ArgumentKind.String, required, maxLength, allowsControlCharacters, allowsEmpty, allowedValues, MinLength: minLength, AllowedControlCharacters: allowedControlCharacters);

    private static ArgumentSpec Integer(string name, bool required = true, int? minValue = null, int? maxValue = null) =>
        new(name, ArgumentKind.Integer, required, MinValue: minValue, MaxValue: maxValue);

    private static ArgumentSpec Boolean(string name, bool required = true) => new(name, ArgumentKind.Boolean, required);

    private static readonly ImmutableDictionary<string, ToolSchema> Schemas = new Dictionary<string, ToolSchema>(StringComparer.Ordinal)
    {
        ["create_folder"] = new(String("path")),
        ["create_file"] = new(String("path"), String("content", maxLength: 100_000, allowsControlCharacters: true, allowsEmpty: true)),
        ["read_text_file"] = new(String("path"), Integer("max_chars", required: false)),
        ["list_directory"] = new(String("path")),
        ["append_file"] = new(String("path"), String("content", maxLength: 100_000, allowsControlCharacters: true, allowsEmpty: true)),
        ["replace_in_file"] = new(String("path"), String("old_text", maxLength: 100_000, allowsControlCharacters: true), String("new_text", maxLength: 100_000, allowsControlCharacters: true, allowsEmpty: true), Boolean("replace_all", required: false)),
        ["copy_path"] = new(String("source"), String("destination"), Boolean("destination_is_directory", required: false)),
        ["move_path"] = new(String("source"), String("destination"), Boolean("destination_is_directory", required: false)),
        ["delete_path"] = new(String("path")),
        ["batch_move_paths"] = new(String("sources"), String("destination"), Boolean("destination_is_directory")),
        ["batch_copy_paths"] = new(String("sources"), String("destination"), Boolean("destination_is_directory")),
        ["batch_delete_paths"] = new(String("paths")),
        ["create_archive"] = new(String("source"), String("destination", required: false)),
        ["extract_archive"] = new(String("path"), String("destination", required: false)),
        ["compare_files"] = new(String("left"), String("right")),
        ["compare_folders"] = new(String("left"), String("right"), Integer("limit", required: false)),
        ["analyze_table"] = new(String("path"), String("sheet", required: false, maxLength: 200)),
        ["analyze_project"] = new(String("folder"), String("path", required: false)),
        ["summarize_document"] = new(String("source"), String("path", required: false)),
        ["restore_document_backup"] = new(String("path"), String("backup_id", required: false, maxLength: 120)),
        ["convert_document"] = new(String("source"), String("target_format", maxLength: 40), String("destination", required: false)),
        ["convert_folder_documents"] = new(String("folder"), String("source_format", maxLength: 40), String("target_format", maxLength: 40), Integer("limit", required: false)),
        ["search_files"] = new(String("query", maxLength: 200, minLength: 2), String("folder", required: false)),
        ["search_folders"] = new(String("query", maxLength: 200, minLength: 2), String("folder", required: false)),
        ["search_text_in_files"] = new(String("query", maxLength: 200, minLength: 2), String("folder", required: false), Integer("limit", required: false)),
        ["find_large_files"] = new(String("folder", required: false), Integer("limit", required: false)),
        ["open_file"] = new(String("path")),
        ["open_folder"] = new(String("path")),
        ["open_url"] = new(String("url", maxLength: 2000)),
        ["search_web"] = new(String("query", maxLength: 300, minLength: 2)),
        ["fetch_webpage"] = new(String("url", maxLength: 2000), Integer("max_chars", required: false)),
        ["extract_webpage_contacts"] = new(String("url", maxLength: 2000), Integer("max_chars", required: false)),
        ["search_webpage_text"] = new(String("url", maxLength: 2000), String("query", maxLength: 300, minLength: 2), Integer("max_chars", required: false)),
        ["search_web_results"] = new(String("query", maxLength: 300, minLength: 2), Integer("max_results", required: false)),
        ["compile_research_report"] = new(String("topic", maxLength: 300, minLength: 3), String("path"), Integer("slide_count", required: false, minValue: 4, maxValue: 20), Boolean("auto_version", required: false)),
        ["compose_email"] = new(String("to", maxLength: 254, minLength: 3), String("subject", required: false, maxLength: 500, allowsEmpty: true), String("body", maxLength: 7500, minLength: 1, allowedControlCharacters: "\r\n\t")),
        ["launch_app"] = new(String("name", maxLength: 200)),
        ["rescan_apps"] = new(),
        ["mcp_call"] = new(String("server", maxLength: 80, minLength: 1), String("tool", maxLength: 200, minLength: 1), String("arguments", required: false, maxLength: 64_000, allowsEmpty: true, allowsControlCharacters: true)),
        ["get_task_history"] = new(Integer("limit", required: false)),
        ["run_shell_command"] = new(String("command", maxLength: 4000, allowsControlCharacters: true), String("shell", required: false, maxLength: 40, allowedValues: ["powershell", "pwsh", "cmd"])),
        ["get_datetime"] = new(String("kind", required: false, maxLength: 40)),
        ["wait"] = new(Integer("milliseconds", minValue: 1, maxValue: 60000)),
        ["get_system_info"] = new(),
        ["get_battery_status"] = new(),
        ["list_processes"] = new(Integer("limit", required: false)),
        ["network_status"] = new(),
        ["get_volume"] = new(),
        ["set_volume"] = new(Integer("level", minValue: 0, maxValue: 100)),
        ["change_volume"] = new(Integer("delta", minValue: -100, maxValue: 100)),
        ["unmute_volume"] = new(),
        ["speak_text"] = new(String("text", maxLength: 500, minLength: 1), Integer("rate", required: false, minValue: -10, maxValue: 10)),
        ["get_clipboard"] = new(),
        ["set_clipboard"] = new(String("text", maxLength: 50_000, allowsControlCharacters: true)),
        ["take_screenshot"] = new(),
        ["describe_screen"] = new(),
        ["list_windows"] = new(),
        ["list_window_elements"] = new(String("window_title", maxLength: 200), Integer("max_items", required: false)),
        ["focus_window"] = new(String("title", maxLength: 200)),
        ["close_window"] = new(String("title", maxLength: 200)),
        ["minimize_active_window"] = new(),
        ["maximize_active_window"] = new(),
        ["restore_active_window"] = new(),
        ["snap_active_window"] = new(String("side", maxLength: 40, allowedValues: ["left", "right"])),
        ["click_element"] = new(String("element_name", maxLength: 200), String("window_title", maxLength: 200), String("button", required: false, maxLength: 20, allowedValues: ["left", "right"])),
        ["click_cursor"] = new(Integer("x"), Integer("y"), String("button", required: false, maxLength: 20, allowedValues: ["left", "right", "middle"]), Boolean("double", required: false), String("window_title", required: false, maxLength: 200, minLength: 1)),
        ["move_cursor"] = new(Integer("x"), Integer("y"), String("window_title", required: false, maxLength: 200, minLength: 1)),
        ["scroll_cursor"] = new(Integer("x"), Integer("y"), String("direction", maxLength: 20, allowedValues: ["up", "down", "left", "right"]), Integer("steps", required: false, minValue: 1, maxValue: 20), String("window_title", required: false, maxLength: 200, minLength: 1)),
        ["drag_cursor"] = new(Integer("start_x"), Integer("start_y"), Integer("end_x"), Integer("end_y"), String("button", required: false, maxLength: 20, allowedValues: ["left", "right", "middle"]), String("window_title", required: false, maxLength: 200, minLength: 1)),
        ["type_text"] = new(String("text", maxLength: 4000), String("window_title", maxLength: 200)),
        ["press_keys"] = new(String("keys", maxLength: 200), String("window_title", maxLength: 200)),
    }.ToImmutableDictionary();

    public static bool CoversExactly(IEnumerable<string> toolNames, out string error)
    {
        var expected = toolNames.Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        var actual = Schemas.Keys.OrderBy(name => name, StringComparer.Ordinal).ToArray();
        var missing = expected.Except(actual, StringComparer.Ordinal).ToArray();
        var extra = actual.Except(expected, StringComparer.Ordinal).ToArray();
        if (missing.Length == 0 && extra.Length == 0)
        {
            error = string.Empty;
            return true;
        }

        error = "missing schemas: " + string.Join(',', missing) + "; extra schemas: " + string.Join(',', extra);
        return false;
    }

    public static string BuildCompactPrompt(IEnumerable<string>? toolNames = null)
    {
        var selectedTools = toolNames ?? AutonomousPlannerToolNames.All;
        var parts = new List<string>();
        foreach (var tool in selectedTools)
        {
            if (!Schemas.TryGetValue(tool, out var schema))
            {
                continue;
            }

            var arguments = schema.Arguments.ToDictionary(argument => argument.Name, StringComparer.Ordinal);
            parts.Add(tool + " " + ToolSchema.Signature(arguments));
        }

        return string.Join("; ", parts) + ". ";
    }

    public static IReadOnlyDictionary<string, object?> RepairScalarArguments(string tool, IReadOnlyDictionary<string, object?> arguments, out IReadOnlyList<string> changes)
    {
        var repairNotes = new List<string>();
        if (!Schemas.TryGetValue(tool, out var schema))
        {
            changes = [];
            return arguments;
        }

        var specs = schema.Arguments.ToDictionary(argument => argument.Name, StringComparer.Ordinal);
        var repaired = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var pair in arguments)
        {
            if (!specs.TryGetValue(pair.Key, out var spec))
            {
                repaired[pair.Key] = pair.Value;
                continue;
            }

            if (pair.Value is null && !spec.Required)
            {
                repairNotes.Add("removed null optional argument '" + pair.Key + "' for tool '" + tool + "'");
                continue;
            }

            if (spec.Kind == ArgumentKind.String && pair.Value is string optionalEmpty && optionalEmpty.Length == 0 && !spec.Required && !spec.AllowsEmpty)
            {
                repairNotes.Add("removed empty optional argument '" + pair.Key + "' for tool '" + tool + "'");
                continue;
            }

            if (spec.Kind == ArgumentKind.Integer && pair.Value is string integerText && int.TryParse(integerText, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var integer))
            {
                repaired[pair.Key] = integer;
                repairNotes.Add("converted argument '" + pair.Key + "' for tool '" + tool + "' to an integer");
                continue;
            }

            if (spec.Kind == ArgumentKind.Boolean && pair.Value is string booleanText)
            {
                if (string.Equals(booleanText.Trim(), "true", StringComparison.OrdinalIgnoreCase))
                {
                    repaired[pair.Key] = true;
                    repairNotes.Add("converted argument '" + pair.Key + "' for tool '" + tool + "' to a boolean");
                    continue;
                }

                if (string.Equals(booleanText.Trim(), "false", StringComparison.OrdinalIgnoreCase))
                {
                    repaired[pair.Key] = false;
                    repairNotes.Add("converted argument '" + pair.Key + "' for tool '" + tool + "' to a boolean");
                    continue;
                }
            }

            repaired[pair.Key] = pair.Value;
        }

        changes = repairNotes;
        return repaired;
    }

    public static bool TryValidate(string tool, IReadOnlyDictionary<string, object?> arguments, out string error)
    {
        error = string.Empty;
        if (!Schemas.TryGetValue(tool, out var schema))
        {
            error = "no autonomous argument schema exists for tool '" + tool + "'";
            return false;
        }

        var specs = schema.Arguments.ToDictionary(argument => argument.Name, StringComparer.Ordinal);
        foreach (var key in arguments.Keys.OrderBy(key => key, StringComparer.Ordinal))
        {
            if (!specs.ContainsKey(key))
            {
                error = "tool '" + tool + "' does not accept argument '" + key + "'";
                return false;
            }
        }

        foreach (var spec in schema.Arguments)
        {
            if (!arguments.TryGetValue(spec.Name, out var value))
            {
                if (spec.Required)
                {
                    error = "tool '" + tool + "' requires argument '" + spec.Name + "'";
                    return false;
                }

                continue;
            }

            if (!MatchesKind(value, spec.Kind))
            {
                error = "argument '" + spec.Name + "' for tool '" + tool + "' must be " + KindName(spec.Kind);
                return false;
            }

            if (value is string text)
            {
                if (spec.Required && !spec.AllowsEmpty && text.Length == 0)
                {
                    error = "argument '" + spec.Name + "' for tool '" + tool + "' must not be empty";
                    return false;
                }

                if (text.Length > spec.MaxLength)
                {
                    error = "argument '" + spec.Name + "' for tool '" + tool + "' exceeds the bounded length";
                    return false;
                }

                if (spec.MinLength is not null && text.Trim().Length < spec.MinLength.Value)
                {
                    error = "argument '" + spec.Name + "' for tool '" + tool + "' is shorter than the supported minimum";
                    return false;
                }

                if (!spec.AllowsControlCharacters && text.Any(character => char.IsControl(character) && spec.AllowedControlCharacters?.Contains(character, StringComparison.Ordinal) != true))
                {
                    error = "argument '" + spec.Name + "' for tool '" + tool + "' contains control characters";
                    return false;
                }

                if (spec.AllowedValues is not null && !spec.AllowedValues.Contains(text, StringComparer.Ordinal))
                {
                    error = "argument '" + spec.Name + "' for tool '" + tool + "' must be one of: " + string.Join(", ", spec.AllowedValues);
                    return false;
                }
            }

            if (spec.Kind == ArgumentKind.Integer && !IntegerWithinRange(value, spec))
            {
                error = "argument '" + spec.Name + "' for tool '" + tool + "' is outside the supported range";
                return false;
            }
        }

        if (string.Equals(tool, "drag_cursor", StringComparison.Ordinal)
            && TryIntegerValue(arguments["start_x"], out var startX)
            && TryIntegerValue(arguments["start_y"], out var startY)
            && TryIntegerValue(arguments["end_x"], out var endX)
            && TryIntegerValue(arguments["end_y"], out var endY)
            && startX == endX
            && startY == endY)
        {
            error = "tool 'drag_cursor' requires different start and end coordinates";
            return false;
        }

        return true;
    }

    private static bool MatchesKind(object? value, ArgumentKind kind) => kind switch
    {
        ArgumentKind.String => value is string,
        ArgumentKind.Boolean => value is bool,
        ArgumentKind.Integer => TryIntegerValue(value, out _),
        _ => false,
    };

    private static bool TryIntegerValue(object? value, out long integer)
    {
        switch (value)
        {
            case int intValue:
                integer = intValue;
                return true;
            case long longValue when longValue is >= int.MinValue and <= int.MaxValue:
                integer = longValue;
                return true;
            case decimal decimalValue when decimalValue == Math.Floor(decimalValue) && decimalValue is >= int.MinValue and <= int.MaxValue:
                integer = (long)decimalValue;
                return true;
            default:
                integer = 0;
                return false;
        }
    }

    private static bool IntegerWithinRange(object? value, ArgumentSpec spec) =>
        TryIntegerValue(value, out var integer)
        && (spec.MinValue is null || integer >= spec.MinValue.Value)
        && (spec.MaxValue is null || integer <= spec.MaxValue.Value);

    private static string KindName(ArgumentKind kind) => kind switch
    {
        ArgumentKind.String => "a string",
        ArgumentKind.Integer => "an integer",
        ArgumentKind.Boolean => "a boolean",
        _ => "the schema type",
    };
}
