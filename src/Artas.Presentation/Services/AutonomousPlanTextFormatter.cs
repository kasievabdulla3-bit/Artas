using System.Globalization;
using Artas.Core.Security;
using Artas.Execution.Orchestration;

namespace Artas.Presentation.Services;

internal static class AutonomousPlanTextFormatter
{
    public static string FormatPlan(IReadOnlyList<AutonomousStep> plan, string? diagnostic, string title = "Автономный план")
    {
        var lines = plan.Select((step, index) =>
        {
            var tool = step.Tool ?? "deterministic-router";
            var arguments = FormatArgumentSummary(step.Arguments);
            var verification = step.Verification is null
                ? string.Empty
                : "\n   verify: " + step.Verification.Type + (step.Verification.Criteria.Count == 0
                    ? string.Empty
                    : "; " + FormatArgumentSummary(step.Verification.Criteria));
            var dependencies = AutonomousDependencyNormalizer.EffectiveDependencies(plan, index);
            var dependencyText = dependencies.Count == 0
                ? "нет"
                : "после шагов: " + string.Join(", ", dependencies);
            return $"{index + 1}. {step.Instruction}\n   tool: {tool}; {arguments}\n   зависимости: {dependencyText}{verification}";
        });
        return title + " (" + plan.Count + " шагов" + (diagnostic is null ? string.Empty : ", " + diagnostic) + "):\n" + string.Join("\n", lines);
    }

    public static string FormatArgumentSummary(IReadOnlyDictionary<string, object?> arguments) =>
        arguments.Count == 0
            ? "без аргументов"
            : string.Join(", ", arguments.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => FormatArgumentKey(pair.Key) + "=" + FormatArgumentValue(pair.Value)));

    public static string FormatVerificationSummary(AutonomousStepVerification verification) =>
        verification.Type + (verification.Criteria.Count == 0 ? string.Empty : "; " + FormatArgumentSummary(verification.Criteria));

    private static string FormatArgumentKey(string key) =>
        ExternalTextSanitizer.SanitizeSingleLine(SecretTextRedactor.Redact(key), 80);

    public static string FormatArgumentValue(object? value)
    {
        if (value is null)
        {
            return "null";
        }

        var text = value switch
        {
            string textValue => textValue,
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty,
        };
        return "\"" + ExternalTextSanitizer.SanitizeSingleLine(SecretTextRedactor.Redact(text), 160) + "\"";
    }
}
