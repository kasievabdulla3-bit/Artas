using Artas.Automation.Contracts;
using Artas.Core.Paths;
using Artas.Core.Security;
using Artas.Execution.Network;

namespace Artas.Execution.Orchestration;

internal static class AutonomousPlanProvenanceValidator
{
    private static readonly Dictionary<string, string[]> InputPathArguments = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["read_text_file"] = ["path"],
        ["list_directory"] = ["path"],
        ["replace_in_file"] = ["path"],
        ["copy_path"] = ["source"],
        ["move_path"] = ["source"],
        ["delete_path"] = ["path"],
        ["create_archive"] = ["source"],
        ["extract_archive"] = ["path"],
        ["compare_files"] = ["left", "right"],
        ["compare_folders"] = ["left", "right"],
        ["analyze_table"] = ["path"],
        ["analyze_project"] = ["folder"],
        ["summarize_document"] = ["source"],
        ["restore_document_backup"] = ["path"],
        ["convert_document"] = ["source"],
        ["convert_folder_documents"] = ["folder"],
        ["search_files"] = ["folder"],
        ["search_folders"] = ["folder"],
        ["search_text_in_files"] = ["folder"],
        ["find_large_files"] = ["folder"],
        ["open_file"] = ["path"],
        ["open_folder"] = ["path"],
        ["batch_move_paths"] = ["destination"],
        ["batch_copy_paths"] = ["destination"],
    };

    private static readonly Dictionary<string, string[]> ProducedPathArguments = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["create_folder"] = ["path"],
        ["create_file"] = ["path"],
        ["append_file"] = ["path"],
        ["copy_path"] = ["destination"],
        ["move_path"] = ["destination"],
        ["create_archive"] = ["destination"],
        ["extract_archive"] = ["destination"],
        ["analyze_project"] = ["path"],
        ["summarize_document"] = ["path"],
        ["convert_document"] = ["destination"],
        ["compile_research_report"] = ["path"],
    };

    public static string? Validate(IReadOnlyList<AutonomousStep> plan, string objective, TrustedRoot? trustedRoot, ScreenSemanticSnapshot? screenSnapshot = null)
    {
        var referenceError = AutonomousStepOutputReferences.ValidateStaticPlan(plan);
        if (referenceError is not null)
        {
            return referenceError;
        }

        var producedPaths = new List<string>();
        for (var index = 0; index < plan.Count; index++)
        {
            var step = plan[index];
            var stepNumber = index + 1;
            if (step.Tool is null)
            {
                continue;
            }

            if (step.Arguments.TryGetValue("url", out var urlValue)
                && urlValue is string url
                && !WebUrlSecurity.TryNormalize(url, out _, out _))
            {
                return "Шаг " + stepNumber + " использует небезопасный или неподдерживаемый URL.";
            }

            if (step.Tool == "compose_email"
                && step.Arguments.TryGetValue("to", out var recipientValue)
                && (recipientValue is not string recipient
                    || !recipient.Contains('@', StringComparison.Ordinal)
                    || !objective.Contains(recipient, StringComparison.OrdinalIgnoreCase)))
            {
                return "Шаг " + stepNumber + " указывает получателя письма, которого не было в задаче.";
            }

            if (step.Tool is "compile_research_report" or "compile_research_report"
                && step.Arguments.TryGetValue("path", out var reportPathValue)
                && reportPathValue is string reportPath)
            {
                var extension = Path.GetExtension(reportPath);
                if (!extension.Equals(".docx", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".pptx", StringComparison.OrdinalIgnoreCase))
                {
                    return "Шаг " + stepNumber + " использует неподдерживаемое расширение документа; доступны только DOCX и PPTX.";
                }
            }

            if (step.Tool is "copy_path" or "move_path"
                && step.Arguments.TryGetValue("source", out var sourceValue)
                && step.Arguments.TryGetValue("destination", out var destinationValue)
                && sourceValue is string source
                && destinationValue is string destination
                && NormalizePathKey(source) == NormalizePathKey(destination))
            {
                return "Шаг " + stepNumber + " использует одинаковый источник и назначение.";
            }

            if (InputPathArguments.TryGetValue(step.Tool, out var inputArguments))
            {
                foreach (var argumentName in inputArguments)
                {
                    if (!step.Arguments.TryGetValue(argumentName, out var value) || value is not string rawPath || rawPath.Trim().Length == 0 || AutonomousStepOutputReferences.IsReference(rawPath))
                    {
                        continue;
                    }

                    var grounding = ClassifyGrounding(rawPath, objective, trustedRoot, producedPaths);
                    if (grounding == PathGrounding.None)
                    {
                        return "Шаг " + stepNumber + " ссылается на путь, который не упоминался, не существует и не создан предыдущим шагом: " + SecretTextRedactor.Redact(ExternalTextSanitizer.SanitizeSingleLine(rawPath, 180));
                    }

                    if (step.Tool == "delete_path" && grounding == PathGrounding.Produced)
                    {
                        return "Шаг " + stepNumber + " удаляет путь, созданный самим планом и не указанный пользователем; такая скрытая очистка запрещена.";
                    }
                }
            }

            if (ProducedPathArguments.TryGetValue(step.Tool, out var producedArguments))
            {
                foreach (var argumentName in producedArguments)
                {
                    if (step.Arguments.TryGetValue(argumentName, out var value) && value is string rawPath && rawPath.Trim().Length != 0 && !AutonomousStepOutputReferences.IsReference(rawPath))
                    {
                        producedPaths.Add(NormalizePathKey(rawPath));
                    }
                }
            }
        }

        return null;
    }

    private static PathGrounding ClassifyGrounding(string rawPath, string objective, TrustedRoot? trustedRoot, IReadOnlyList<string> producedPaths)
    {
        var trimmed = rawPath.Trim();
        if (MentionedInObjective(trimmed, objective))
        {
            return PathGrounding.Mentioned;
        }

        foreach (var candidate in Candidates(trimmed, trustedRoot))
        {
            if (File.Exists(candidate) || Directory.Exists(candidate))
            {
                return PathGrounding.Existing;
            }
        }

        var key = NormalizePathKey(trimmed);
        return producedPaths.Contains(key, StringComparer.Ordinal) ? PathGrounding.Produced : PathGrounding.None;
    }

    private enum PathGrounding
    {
        None,
        Mentioned,
        Existing,
        Produced,
    }

    private static bool MentionedInObjective(string rawPath, string objective)
    {
        if (objective.Contains(rawPath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var normalized = NormalizePathKey(rawPath);
        if (objective.Contains(normalized, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var fileName = Path.GetFileName(normalized.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return fileName.Length >= 3 && objective.Contains(fileName, StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> Candidates(string rawPath, TrustedRoot? trustedRoot)
    {
        if (KnownUserFolders.TryResolveAliasedPath(rawPath, out var aliased) && !string.IsNullOrWhiteSpace(aliased))
        {
            yield return aliased;
            yield break;
        }

        if (Path.IsPathRooted(rawPath))
        {
            string? rooted = null;
            try
            {
                rooted = Path.GetFullPath(rawPath);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
            }

            if (rooted is not null)
            {
                yield return rooted;
            }

            yield break;
        }

        if (trustedRoot is null)
        {
            yield break;
        }

        string? combined = null;
        try
        {
            combined = Path.GetFullPath(Path.Combine(trustedRoot.FullPath, rawPath));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
        }

        if (combined is not null)
        {
            yield return combined;
        }
    }

    private static string NormalizePathKey(string path)
    {
        var normalized = path.Trim().Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        while (normalized.Length > 1 && normalized.EndsWith(Path.DirectorySeparatorChar))
        {
            normalized = normalized[..^1];
        }

        return OperatingSystem.IsWindows() ? normalized.ToUpperInvariant() : normalized;
    }
}
