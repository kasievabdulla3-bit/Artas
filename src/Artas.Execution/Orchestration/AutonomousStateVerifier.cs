using System.Globalization;
using System.Text;
using System.Text.Json;
using Artas.Automation.Contracts;
using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Execution.Tools;

namespace Artas.Execution.Orchestration;

public sealed class AutonomousStateVerifier(IWindowController? windowController = null, IWindowElementInspector? elementInspector = null) : IAutonomousStateVerifier
{
    private const long MaxVerifiedTextBytes = 2_000_000;

    public async Task<AutonomousStateVerificationResult> VerifyAsync(AutonomousStepVerification verification, TrustedRoot? trustedRoot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(verification);
        if (!AutonomousStepVerification.IsSupportedType(verification.Type))
        {
            return new AutonomousStateVerificationResult(null, "неподдерживаемый тип постусловия: " + verification.Type);
        }

        return verification.Type.StartsWith("window_element_", StringComparison.Ordinal)
            ? await VerifyWindowElementAsync(verification, cancellationToken).ConfigureAwait(false)
            : VerifyFileState(verification, trustedRoot);
    }

    private static AutonomousStateVerificationResult VerifyFileState(AutonomousStepVerification verification, TrustedRoot? trustedRoot)
    {
        if (trustedRoot is null)
        {
            return new AutonomousStateVerificationResult(null, "путь постусловия нельзя безопасно проверить без доверенной папки");
        }

        var rawPath = CriterionString(verification, "path");
        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.Length > 1000 || rawPath.Any(char.IsControl))
        {
            return new AutonomousStateVerificationResult(false, "постусловие содержит недопустимый путь");
        }

        string path;
        try
        {
            path = SafePathResolver.ResolveWithin(trustedRoot, rawPath);
        }
        catch (ArtasException ex)
        {
            return new AutonomousStateVerificationResult(false, "путь постусловия небезопасен или вне доверенной папки: " + ex.UserMessage);
        }

        try
        {
            bool? matches = verification.Type switch
            {
                "file_exists" => File.Exists(path),
                "dir_exists" => Directory.Exists(path),
                "file_absent" => !File.Exists(path) && !Directory.Exists(path),
                "path_exists" => File.Exists(path) || Directory.Exists(path),
                "file_contains" => VerifyFileContains(path, CriterionString(verification, "text"), shouldContain: true),
                "file_not_contains" => VerifyFileContains(path, CriterionString(verification, "text"), shouldContain: false),
                "file_min_size" => VerifyMinimumSize(path, verification),
                "file_suffix" => VerifySuffix(path, verification),
                "json_valid" => JsonIsValid(path),
                _ => null,
            };
            if (matches is null)
            {
                return new AutonomousStateVerificationResult(null, "постусловие не удалось объективно проверить в безопасных пределах");
            }

            return Result(matches.Value, verification.Type);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AutonomousStateVerificationResult(false, "проверка постусловия завершилась ошибкой доступа или чтения");
        }
    }

    private async Task<AutonomousStateVerificationResult> VerifyWindowElementAsync(AutonomousStepVerification verification, CancellationToken cancellationToken)
    {
        var windowTitle = CriterionString(verification, "window_title");
        var elementName = CriterionString(verification, "element_name");
        var controlType = CriterionString(verification, "control_type");
        if (string.IsNullOrWhiteSpace(windowTitle) || string.IsNullOrWhiteSpace(elementName)
            || windowTitle.Length > 200 || elementName.Length > 200
            || windowTitle.Any(char.IsControl) || elementName.Any(char.IsControl)
            || (controlType is not null && (controlType.Length > 80 || controlType.Any(char.IsControl))))
        {
            return new AutonomousStateVerificationResult(false, verification.Type + " требует корректные window_title и element_name");
        }

        if (windowController is null || elementInspector is null)
        {
            return new AutonomousStateVerificationResult(null, "проверка UI-элемента недоступна без window/accessibility backend");
        }

        try
        {
            var windows = await windowController.ListWindowsAsync(cancellationToken).ConfigureAwait(false);
            if (!WindowTargetResolver.TryResolveByTitle(windows, windowTitle, out var window, out var windowError) || window is null)
            {
                return new AutonomousStateVerificationResult(null, "окно для проверки UI-элемента не найдено однозначно: " + windowError);
            }

            var geometry = await windowController.GetWindowGeometryAsync(window.Id, cancellationToken).ConfigureAwait(false);
            if (geometry is null)
            {
                return new AutonomousStateVerificationResult(null, "не удалось проверить геометрию окна для UI-постусловия");
            }

            var inspection = await elementInspector.InspectWindowAsync(window, geometry, cancellationToken).ConfigureAwait(false);
            if (inspection.Status != WindowElementInspectionStatus.Success)
            {
                return new AutonomousStateVerificationResult(null, "дерево доступности для UI-постусловия недоступно: " + (inspection.Diagnostic ?? inspection.Status.ToString()));
            }

            if (inspection.ScanTruncated)
            {
                return new AutonomousStateVerificationResult(null, "дерево доступности усечено, поэтому отсутствие или уникальность элемента не доказаны");
            }

            var canonicalName = NormalizeName(elementName);
            var matches = inspection.Elements
                .Where(element => string.Equals(NormalizeName(element.Name), canonicalName, StringComparison.OrdinalIgnoreCase))
                .Where(element => controlType is null || string.Equals(NormalizeName(element.Role), NormalizeName(controlType), StringComparison.OrdinalIgnoreCase))
                .ToArray();
            bool matchesExpectation;
            if (matches.Length == 0)
            {
                matchesExpectation = verification.Type == "window_element_absent";
            }
            else if (matches.Length > 1)
            {
                matchesExpectation = false;
            }
            else
            {
                var element = matches[0];
                if ((verification.Type is "window_element_enabled" or "window_element_disabled" or "window_element_visible") && !element.StateKnown)
                {
                    return new AutonomousStateVerificationResult(null, "состояние UI-элемента не удалось объективно прочитать");
                }

                matchesExpectation = verification.Type switch
                {
                    "window_element_absent" => false,
                    "window_element_exists" => true,
                    "window_element_visible" => IsVisibleWithinWindow(element, geometry),
                    "window_element_enabled" => element.Enabled,
                    "window_element_disabled" => !element.Enabled,
                    _ => false,
                };
            }

            return Result(matchesExpectation, verification.Type);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException)
        {
            return new AutonomousStateVerificationResult(null, "проверка UI-элемента недоступна: " + ex.Message);
        }
    }

    private static AutonomousStateVerificationResult Result(bool matches, string type) =>
        new(matches, matches ? "постусловие выполнено" : "проверка постусловия не выполнена: " + type);

    private static bool? VerifyFileContains(string path, string? needle, bool shouldContain)
    {
        if (string.IsNullOrEmpty(needle) || !File.Exists(path))
        {
            return false;
        }

        if (new FileInfo(path).Length > MaxVerifiedTextBytes)
        {
            return null;
        }

        using var reader = new StreamReader(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false));
        var present = reader.ReadToEnd().Contains(needle, StringComparison.Ordinal);
        return shouldContain ? present : !present;
    }

    private static bool VerifyMinimumSize(string path, AutonomousStepVerification verification)
    {
        if (!TryGetInt64(verification, "value", out var minimum) && !TryGetInt64(verification, "text", out minimum))
        {
            return false;
        }

        return File.Exists(path) && new FileInfo(path).Length >= Math.Max(0, minimum);
    }

    private static bool VerifySuffix(string path, AutonomousStepVerification verification)
    {
        var suffix = CriterionString(verification, "value") ?? CriterionString(verification, "text");
        if (string.IsNullOrWhiteSpace(suffix) || suffix.Length > 40 || suffix.Any(char.IsControl))
        {
            return false;
        }

        if (suffix[0] != '.')
        {
            suffix = "." + suffix;
        }

        return File.Exists(path) && string.Equals(Path.GetExtension(path), suffix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool JsonIsValid(string path)
    {
        if (!File.Exists(path) || new FileInfo(path).Length > MaxVerifiedTextBytes)
        {
            return false;
        }

        using var document = JsonDocument.Parse(File.ReadAllText(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false)));
        return document.RootElement.ValueKind != JsonValueKind.Undefined;
    }

    private static bool TryGetInt64(AutonomousStepVerification verification, string key, out long value)
    {
        value = 0;
        if (!verification.Criteria.TryGetValue(key, out var raw) || raw is null)
        {
            return false;
        }

        switch (raw)
        {
            case int integer:
                value = integer;
                return true;
            case long longInteger:
                value = longInteger;
                return true;
            case decimal number when number == Math.Floor(number) && number <= long.MaxValue && number >= long.MinValue:
                value = (long)number;
                return true;
            case string text when long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return true;
            default:
                return false;
        }
    }

    private static string? CriterionString(AutonomousStepVerification verification, string key) =>
        verification.Criteria.TryGetValue(key, out var value) ? value?.ToString() : null;

    private static string NormalizeName(string value) =>
        string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim();

    private static bool IsVisibleWithinWindow(WindowElementInfo element, WindowGeometry window)
    {
        if (element.Offscreen || !element.GeometryKnown || element.Width < 2 || element.Height < 2)
        {
            return false;
        }

        var horizontalOverlap = Math.Min(element.X + element.Width, window.X + window.Width) - Math.Max(element.X, window.X);
        var verticalOverlap = Math.Min(element.Y + element.Height, window.Y + window.Height) - Math.Max(element.Y, window.Y);
        return horizontalOverlap > 0 && verticalOverlap > 0;
    }
}
