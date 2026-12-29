namespace Artas.Execution.Orchestration;

public sealed record AutonomousStepVerification(string Type, IReadOnlyDictionary<string, object?> Criteria)
{
    public static readonly IReadOnlyList<string> SupportedTypeNames = Array.AsReadOnly(
    [
        "file_exists",
        "file_absent",
        "dir_exists",
        "path_exists",
        "file_contains",
        "file_not_contains",
        "file_min_size",
        "file_suffix",
        "json_valid",
        "window_element_exists",
        "window_element_absent",
        "window_element_visible",
        "window_element_enabled",
        "window_element_disabled",
    ]);

    private static readonly HashSet<string> SupportedTypes = new(SupportedTypeNames, StringComparer.Ordinal);

    private static readonly HashSet<string> AllowedCriteriaKeys = new(StringComparer.Ordinal)
    {
        "path",
        "text",
        "value",
        "window_title",
        "element_name",
        "control_type",
    };

    public static bool IsSupportedType(string type) => SupportedTypes.Contains(type);

    public static bool IsAllowedCriteriaKey(string key) => AllowedCriteriaKeys.Contains(key);

    public static bool HasValidCriteriaShape(string type, IReadOnlyDictionary<string, object?> criteria)
    {
        if (type.StartsWith("window_element_", StringComparison.Ordinal))
        {
            return HasOnlyKeys(criteria, "window_title", "element_name", "control_type")
                && IsVisibleString(criteria, "window_title", 200)
                && IsVisibleString(criteria, "element_name", 200)
                && (!criteria.ContainsKey("control_type") || IsVisibleString(criteria, "control_type", 80));
        }

        if (!HasOnlyKeys(criteria, "path", "text", "value") || !IsVisibleString(criteria, "path", 1000))
        {
            return false;
        }

        return type switch
        {
            "file_contains" or "file_not_contains" => !criteria.ContainsKey("value") && IsVisibleString(criteria, "text", 1000),
            "file_min_size" => !criteria.ContainsKey("text") && criteria.TryGetValue("value", out var value) && IsIntegerLike(value),
            "file_suffix" => IsVisibleString(criteria, "value", 40) != IsVisibleString(criteria, "text", 40),
            _ => !criteria.ContainsKey("text") && !criteria.ContainsKey("value"),
        };
    }

    private static bool HasOnlyKeys(IReadOnlyDictionary<string, object?> criteria, params string[] allowed) =>
        criteria.Keys.All(allowed.Contains);

    private static bool IsVisibleString(IReadOnlyDictionary<string, object?> criteria, string key, int maxLength) =>
        criteria.TryGetValue(key, out var value)
        && value is string text
        && text.Length != 0
        && text.Length <= maxLength
        && !text.Any(char.IsControl);

    private static bool IsIntegerLike(object? value) => value switch
    {
        int or long => true,
        decimal number => number == Math.Floor(number) && number <= long.MaxValue && number >= long.MinValue,
        string text => long.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out _),
        _ => false,
    };
}
