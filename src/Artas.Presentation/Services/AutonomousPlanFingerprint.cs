using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Artas.Execution.Orchestration;

namespace Artas.Presentation.Services;

internal static class AutonomousPlanFingerprint
{
    public static string Create(string objective, IReadOnlyList<AutonomousStep> plan, string purpose = "initial", string? trustedRootPath = null)
    {
        var canonical = new
        {
            purpose,
            objective,
            trustedRootPath,
            steps = plan.Select((step, index) => new
            {
                instruction = step.Instruction,
                tool = step.Tool,
                args = step.Arguments
                    .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .ToDictionary(pair => pair.Key, pair => CanonicalValue(pair.Value), StringComparer.Ordinal),
                verifyType = step.Verification?.Type,
                verifyArgs = step.Verification?.Criteria
                    .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .ToDictionary(pair => pair.Key, pair => CanonicalValue(pair.Value), StringComparer.Ordinal),
                dependsOn = AutonomousDependencyNormalizer.EffectiveDependencies(plan, index).ToArray(),
            }).ToArray(),
        };
        var json = JsonSerializer.Serialize(canonical);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }

    private static object? CanonicalValue(object? value) => value switch
    {
        null or string or bool or int or long or decimal or double => value,
        _ => value.ToString(),
    };
}
