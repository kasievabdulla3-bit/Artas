using System.Text.RegularExpressions;
using Artas.Core.Paths;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Orchestration;

internal static class AutonomousStepOutputReferences
{
    private const int MaxOutputOrdinal = 30;
    private static readonly Regex ReferencePattern = new("^\\$step([1-9][0-9]{0,2})\\.(paths\\[([1-9][0-9]{0,2}|\\*)\\]|text)$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> PathProducerTools = new(StringComparer.Ordinal)
    {
        "search_files", "search_folders", "search_text_in_files", "find_large_files",
    };

    private static readonly HashSet<string> TextProducerTools = new(StringComparer.Ordinal)
    {
        "get_clipboard", "get_battery_status",
    };

    private static readonly HashSet<string> BatchPathProducerTools = new(StringComparer.Ordinal)
    {
        "search_files", "search_folders", "search_text_in_files",
    };

    private static readonly Dictionary<string, string[]> TextReferenceArguments = new(StringComparer.Ordinal)
    {
        ["create_file"] = ["content"],
        ["append_file"] = ["content"],
        ["speak_text"] = ["text"],
    };

    private static readonly Dictionary<string, string[]> ReferenceArguments = new(StringComparer.Ordinal)
    {
        ["read_text_file"] = ["path"],
        ["list_directory"] = ["path"],
        ["append_file"] = ["path"],
        ["replace_in_file"] = ["path"],
        ["copy_path"] = ["source", "destination"],
        ["move_path"] = ["source", "destination"],
        ["delete_path"] = ["path"],
        ["create_archive"] = ["source"],
        ["extract_archive"] = ["path"],
        ["compare_files"] = ["left", "right"],
        ["compare_folders"] = ["left", "right"],
        ["analyze_table"] = ["path"],
        ["analyze_project"] = ["folder"],
        ["summarize_document"] = ["source"],
        ["convert_document"] = ["source"],
        ["open_file"] = ["path"],
        ["open_folder"] = ["path"],
        ["batch_move_paths"] = ["destination"],
        ["batch_copy_paths"] = ["destination"],
    };

    private static readonly Dictionary<string, string[]> BatchPathSetReferenceArguments = new(StringComparer.Ordinal)
    {
        ["batch_move_paths"] = ["sources"],
        ["batch_copy_paths"] = ["sources"],
        ["batch_delete_paths"] = ["paths"],
    };

    public static bool IsReference(string value) => ReferencePattern.IsMatch(value);

    public static bool IsTextReference(string value) =>
        ReferencePattern.IsMatch(value) && value.EndsWith(".text", StringComparison.Ordinal);

    public static bool IsPathReference(string value) =>
        ReferencePattern.IsMatch(value) && value.Contains(".paths[", StringComparison.Ordinal);

    public static bool IsBatchPathReference(string value) =>
        ReferencePattern.IsMatch(value) && value.EndsWith(".paths[*]", StringComparison.Ordinal);

    public static bool IsReferenceLike(string value) =>
        value.StartsWith("$step", StringComparison.Ordinal)
        || (value.StartsWith('$') && (value.Contains(".paths[", StringComparison.Ordinal) || value.Contains(".text", StringComparison.Ordinal)));

    public static int? ReferenceStepNumber(string value) =>
        TryParse(value, out var reference) ? reference.StepNumber : null;

    public static string? ValidateStaticPlan(IReadOnlyList<AutonomousStep> plan)
    {
        for (var index = 0; index < plan.Count; index++)
        {
            var step = plan[index];
            if (step.Tool is null)
            {
                foreach (var pair in step.Arguments)
                {
                    if (pair.Value is string text && IsReferenceLike(text))
                    {
                        return "Step " + (index + 1) + " uses a step-output reference in an indirect instruction; only allowlisted direct tools can consume bounded step outputs.";
                    }
                }

                continue;
            }

            foreach (var pair in step.Arguments)
            {
                if (pair.Value is not string text || !IsReferenceLike(text))
                {
                    continue;
                }

                var error = ValidateSingleReference(plan, index, step, pair.Key, text);
                if (error is not null)
                {
                    return error;
                }
            }

            var copiedQueryError = ValidateCopiedScanQuery(plan, index, step);
            if (copiedQueryError is not null)
            {
                return copiedQueryError;
            }
        }

        return null;
    }

    public static bool TryResolve(IReadOnlyList<AutonomousStep> plan, int index, IReadOnlyList<ToolExecutionResult?> outcomes, out AutonomousStep resolvedStep, out IReadOnlySet<string>? stepOutputTextArguments, out string? error)
    {
        var step = plan[index];
        var changed = false;
        var textArguments = new HashSet<string>(StringComparer.Ordinal);
        stepOutputTextArguments = null;
        var arguments = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var pair in step.Arguments)
        {
            arguments[pair.Key] = pair.Value;
        }
        foreach (var pair in step.Arguments)
        {
            if (pair.Value is not string text || !IsReferenceLike(text))
            {
                continue;
            }

            var staticError = step.Tool is null
                ? "Step " + (index + 1) + " uses a step-output reference in an indirect instruction; only allowlisted direct tools can consume bounded step outputs."
                : ValidateSingleReference(plan, index, step, pair.Key, text);
            if (staticError is not null)
            {
                resolvedStep = step;
                error = staticError;
                return false;
            }

            var reference = Parse(text);
            var output = outcomes[reference.StepNumber - 1];
            if (output is null || output.Status != ToolExecutionStatus.Success)
            {
                resolvedStep = step;
                error = "Step " + (index + 1) + " cannot resolve output reference '" + text + "' because step " + reference.StepNumber + " did not complete successfully.";
                return false;
            }

            if (reference.Kind == StepOutputReferenceKind.Path)
            {
                if (output.OutputPaths is null || reference.OutputOrdinal > output.OutputPaths.Count)
                {
                    resolvedStep = step;
                    error = "Step " + (index + 1) + " cannot resolve output reference '" + text + "' because step " + reference.StepNumber + " did not produce that bounded path result.";
                    return false;
                }

                var path = output.OutputPaths[reference.OutputOrdinal - 1];
                if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl))
                {
                    resolvedStep = step;
                    error = "Step " + (index + 1) + " resolved an invalid path output from step " + reference.StepNumber + "; execution stopped before dispatch.";
                    return false;
                }

                arguments[pair.Key] = path;
            }
            else if (reference.Kind == StepOutputReferenceKind.PathSet)
            {
                if (output.OutputPaths is null || output.OutputPaths.Count == 0 || output.OutputPaths.Count > MaxOutputOrdinal)
                {
                    resolvedStep = step;
                    error = "Step " + (index + 1) + " cannot resolve batch output reference '" + text + "' because step " + reference.StepNumber + " did not produce a bounded non-empty path result set.";
                    return false;
                }

                if (!output.OutputIsComplete)
                {
                    resolvedStep = step;
                    error = "Step " + (index + 1) + " cannot mutate all scan results because step " + reference.StepNumber + " reported a bounded or incomplete scan; a partial batch mutation was not executed. Narrow the scan or repeat it in a smaller folder.";
                    return false;
                }

                var paths = new string[output.OutputPaths.Count];
                for (var outputIndex = 0; outputIndex < output.OutputPaths.Count; outputIndex++)
                {
                    var path = output.OutputPaths[outputIndex];
                    if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl))
                    {
                        resolvedStep = step;
                        error = "Step " + (index + 1) + " resolved an invalid path output from step " + reference.StepNumber + "; execution stopped before dispatch.";
                        return false;
                    }

                    paths[outputIndex] = path;
                }

                if (paths.Distinct(TrustedRoot.PathComparison == StringComparison.OrdinalIgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).Count() != paths.Length)
                {
                    resolvedStep = step;
                    error = "Step " + (index + 1) + " resolved duplicate batch path outputs from step " + reference.StepNumber + "; execution stopped before dispatch.";
                    return false;
                }

                arguments[pair.Key] = paths;
            }
            else
            {
                if (output.OutputText is null)
                {
                    resolvedStep = step;
                    error = "Step " + (index + 1) + " cannot resolve output reference '" + text + "' because step " + reference.StepNumber + " did not produce complete bounded text output.";
                    return false;
                }

                if (output.OutputText.Any(character => char.IsControl(character) && character is not '\r' and not '\n' and not '\t'))
                {
                    resolvedStep = step;
                    error = "Step " + (index + 1) + " resolved text output with unsupported control characters from step " + reference.StepNumber + "; execution stopped before dispatch.";
                    return false;
                }

                arguments[pair.Key] = output.OutputText;
                textArguments.Add(pair.Key);
            }

            changed = true;
        }

        resolvedStep = changed ? step with { Arguments = arguments } : step;
        stepOutputTextArguments = textArguments.Count == 0 ? null : textArguments;
        error = null;
        return true;
    }

    private static string? ValidateCopiedScanQuery(IReadOnlyList<AutonomousStep> plan, int index, AutonomousStep step)
    {
        if (step.Tool is null || !ReferenceArguments.TryGetValue(step.Tool, out var consumerArguments))
        {
            return null;
        }

        var dependencies = AutonomousDependencyNormalizer.EffectiveDependencies(plan, index);
        foreach (var dependency in dependencies)
        {
            var producer = plan[dependency - 1];
            if (producer.Tool is null
                || !PathProducerTools.Contains(producer.Tool)
                || !producer.Arguments.TryGetValue("query", out var queryValue)
                || queryValue is not string query
                || query.Trim().Length < 2)
            {
                continue;
            }

            foreach (var argumentName in consumerArguments)
            {
                if ((step.Tool is "batch_move_paths" or "batch_copy_paths") && string.Equals(argumentName, "destination", StringComparison.Ordinal))
                {
                    continue;
                }

                if (!step.Arguments.TryGetValue(argumentName, out var pathValue)
                    || pathValue is not string path
                    || IsReference(path)
                    || !PathCopiesQuery(path, query))
                {
                    continue;
                }

                return "Step " + (index + 1) + " copies scan query '" + ExternalTextSanitizer.SanitizeSingleLine(query, 120) + "' into path-like argument '" + argumentName + "' instead of using an exact bounded output reference such as $step" + dependency + ".paths[1]; planner output was not shown for approval.";
            }
        }

        return null;
    }

    private static bool PathCopiesQuery(string path, string query)
    {
        static string Normalize(string value) => value.Trim().Replace('\\', '/').Trim('/');
        var normalizedPath = Normalize(path);
        var normalizedQuery = Normalize(query);
        if (normalizedPath.Length == 0 || normalizedQuery.Length == 0)
        {
            return false;
        }

        if (string.Equals(normalizedPath, normalizedQuery, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var segments = normalizedPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length != 0
            && (string.Equals(segments[0], normalizedQuery, StringComparison.OrdinalIgnoreCase)
                || string.Equals(segments[^1], normalizedQuery, StringComparison.OrdinalIgnoreCase));
    }

    private static string? ValidateSingleReference(IReadOnlyList<AutonomousStep> plan, int index, AutonomousStep step, string argumentName, string text)
    {
        var tool = step.Tool!;
        var stepNumber = index + 1;
        if (!TryParse(text, out var reference))
        {
            return "Step " + stepNumber + " uses malformed step-output reference '" + ExternalTextSanitizer.SanitizeSingleLine(text, 120) + "'; expected exactly $step<N>.paths[<1-based ordinal>], $step<N>.paths[*] or $step<N>.text.";
        }

        var arguments = reference.Kind switch
        {
            StepOutputReferenceKind.Path => ReferenceArguments.GetValueOrDefault(tool),
            StepOutputReferenceKind.PathSet => BatchPathSetReferenceArguments.GetValueOrDefault(tool),
            _ => TextReferenceArguments.GetValueOrDefault(tool),
        };
        if (arguments is null || !arguments.Contains(argumentName, StringComparer.Ordinal))
        {
            return "Step " + stepNumber + " uses a step-output reference in unsupported argument '" + argumentName + "' of tool '" + tool + "'.";
        }

        if (reference.StepNumber >= stepNumber || reference.StepNumber > plan.Count)
        {
            return "Step " + stepNumber + " references output of current, future or missing step " + reference.StepNumber + ".";
        }

        if (!AutonomousDependencyNormalizer.EffectiveDependencies(plan, index).Contains(reference.StepNumber))
        {
            return "Step " + stepNumber + " consumes output of step " + reference.StepNumber + " without declaring that exact dependency; partial stale output would be unsafe.";
        }

        var producerTool = plan[reference.StepNumber - 1].Tool;
        if (reference.Kind == StepOutputReferenceKind.Text)
        {
            return producerTool is null || !TextProducerTools.Contains(producerTool)
                ? "Step " + stepNumber + " references text output of step " + reference.StepNumber + ", but that step is not an approved bounded text-producing tool."
                : null;
        }

        if (producerTool is null || !PathProducerTools.Contains(producerTool))
        {
            return "Step " + stepNumber + " references output of step " + reference.StepNumber + ", but that step is not a bounded path-producing scan.";
        }

        if (reference.Kind == StepOutputReferenceKind.PathSet && !BatchPathProducerTools.Contains(producerTool))
        {
            return "Step " + stepNumber + " batch-references output of step " + reference.StepNumber + ", but only complete query/content scan results can feed a batch mutation; ranked top-N scans are inherently incomplete.";
        }

        if (!ConsumerAcceptsProducerKind(tool, argumentName, producerTool))
        {
            return "Step " + stepNumber + " uses a " + (producerTool == "search_folders" ? "folder" : "file") + " scan result in argument '" + argumentName + "' of tool '" + tool + "', which expects a different path kind; execution was not shown for approval.";
        }

        if (tool is "move_path" or "copy_path" or "batch_move_paths" or "batch_copy_paths"
            && string.Equals(argumentName, "destination", StringComparison.Ordinal)
            && producerTool == "search_folders"
            && (!step.Arguments.TryGetValue("destination_is_directory", out var directoryFlag) || directoryFlag is not bool enabled || !enabled))
        {
            return "Step " + stepNumber + " uses a found folder as move/copy destination without destination_is_directory:true; a missing folder could otherwise be misinterpreted as a file target.";
        }

        return null;
    }

    private static bool ConsumerAcceptsProducerKind(string tool, string argumentName, string producerTool)
    {
        var producerIsFolder = producerTool == "search_folders";
        var consumerNeedsFolder = tool is "open_folder" or "list_directory" or "compare_folders" or "analyze_project"
            || ((tool is "move_path" or "copy_path" or "batch_move_paths" or "batch_copy_paths") && string.Equals(argumentName, "destination", StringComparison.Ordinal));
        var consumerNeedsFile = tool is "open_file" or "read_text_file" or "append_file" or "replace_in_file" or "analyze_table" or "summarize_document" or "convert_document" or "extract_archive" or "compare_files";
        var consumerAcceptsEither = ((tool is "batch_move_paths" or "batch_copy_paths") && string.Equals(argumentName, "sources", StringComparison.Ordinal))
            || (tool == "batch_delete_paths" && string.Equals(argumentName, "paths", StringComparison.Ordinal));
        return consumerAcceptsEither || (consumerNeedsFolder ? producerIsFolder : consumerNeedsFile ? !producerIsFolder : true);
    }

    private static bool TryParse(string text, out StepOutputReference reference)
    {
        reference = default;
        var match = ReferencePattern.Match(text);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var stepNumber))
        {
            return false;
        }

        if (match.Groups[2].Value == "text")
        {
            reference = new StepOutputReference(stepNumber, 0, StepOutputReferenceKind.Text);
            return true;
        }

        if (match.Groups[3].Value == "*")
        {
            reference = new StepOutputReference(stepNumber, 0, StepOutputReferenceKind.PathSet);
            return true;
        }

        if (!int.TryParse(match.Groups[3].Value, out var ordinal) || ordinal is < 1 or > MaxOutputOrdinal)
        {
            return false;
        }

        reference = new StepOutputReference(stepNumber, ordinal, StepOutputReferenceKind.Path);
        return true;
    }

    private static StepOutputReference Parse(string text)
    {
        var match = ReferencePattern.Match(text);
        var stepNumber = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        if (match.Groups[2].Value == "text")
        {
            return new StepOutputReference(stepNumber, 0, StepOutputReferenceKind.Text);
        }

        return match.Groups[3].Value == "*"
            ? new StepOutputReference(stepNumber, 0, StepOutputReferenceKind.PathSet)
            : new StepOutputReference(stepNumber, int.Parse(match.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture), StepOutputReferenceKind.Path);
    }

    private enum StepOutputReferenceKind
    {
        Path,
        PathSet,
        Text,
    }

    private readonly record struct StepOutputReference(int StepNumber, int OutputOrdinal, StepOutputReferenceKind Kind);
}
