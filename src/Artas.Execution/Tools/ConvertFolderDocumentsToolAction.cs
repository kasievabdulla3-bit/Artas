using System.Security.Cryptography;
using System.Text;
using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Core.Routing;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class ConvertFolderDocumentsToolAction : TrustedFileToolAction
{
    private const int MaxFiles = 30;
    private const int ScanMaxEntries = 5000;
    private static readonly TimeSpan ScanBudget = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ConversionBudget = TimeSpan.FromSeconds(15);
    private static readonly HashSet<string> InputFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".csv", ".docx", ".xlsx", ".rtf", ".pptx", ".pdf",
    };
    private static readonly HashSet<string> OutputFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".docx", ".xlsx", ".pptx", ".rtf", ".pdf",
    };

    public override ToolDefinition Definition { get; } = new("convert_folder_documents", "Batch-convert bounded direct-child documents in one trusted folder without recursion, overwrite, cloud upload, macros, or format fakery.", ToolRiskLevel.Destructive, false, true, false);

    public override async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var plan = await BuildPlanAsync(request, cancellationToken).ConfigureAwait(false);
        if (plan.Error is not null)
        {
            return ToolValidationResult.Blocked(plan.Error, plan.Folder);
        }

        var collisionText = plan.Collisions == 0 ? string.Empty : $"; {plan.Collisions} occupied targets will be skipped";
        var incompleteText = plan.Incomplete ? "; scan was incomplete" : string.Empty;
        return ToolValidationResult.RequiresConfirmation(
            $"Batch conversion creates up to {plan.Selected.Count} new {plan.TargetFormat.TrimStart('.').ToUpperInvariant()} files in one folder and never overwrites existing files{collisionText}{incompleteText}.",
            plan.Folder!,
            OperationFingerprint(plan.Fingerprint!, plan.Folder, plan.SourceFormat, plan.TargetFormat, plan.Selected.Count), new ToolConfirmationFacts(plan.Folder, plan.Folder is null ? null : [plan.Folder], plan.Selected.Count, null, false, true, "Будут созданы новые converted-документы без overwrite.", "Отмена не создаёт документы."));
    }

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var plan = await BuildPlanAsync(request, cancellationToken).ConfigureAwait(false);
        if (plan.Error is not null)
        {
            return ToolExecutionResult.Blocked(plan.Error);
        }

        var single = new ConvertDocumentToolAction();
        var converted = 0;
        var collisions = 0;
        var failed = 0;
        var incomplete = plan.Incomplete || plan.CandidateCount > plan.Selected.Count;
        var deadline = DateTime.UtcNow + ConversionBudget;
        foreach (var source in plan.Selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DateTime.UtcNow >= deadline)
            {
                incomplete = true;
                break;
            }

            var target = Path.ChangeExtension(source, plan.TargetFormat);
            if (PathOccupied(target))
            {
                collisions++;
                continue;
            }

            var arguments = new Dictionary<string, object?>
            {
                ["source"] = source,
                ["target_format"] = plan.TargetFormat.TrimStart('.'),
                ["destination"] = target,
            };
            var childRequest = new ToolExecutionRequest(new FastIntent("convert_document", arguments, .95), RequireRoot(request), null, request.Origin);
            var result = await single.ExecuteAsync(childRequest, cancellationToken).ConfigureAwait(false);
            if (result.Status == ToolExecutionStatus.Success)
            {
                converted++;
            }
            else if (PathOccupied(target))
            {
                collisions++;
            }
            else
            {
                failed++;
            }
        }

        if (converted == 0 && collisions == 0 && failed == 0)
        {
            return ToolExecutionResult.Failed("Batch conversion budget expired before any document could be processed.");
        }

        var details = new List<string>
        {
            $"{converted} converted",
        };
        if (collisions != 0)
        {
            details.Add($"{collisions} occupied targets skipped without overwrite");
        }

        if (failed != 0)
        {
            details.Add($"{failed} failed or unsupported inputs skipped");
        }

        if (plan.CandidateCount > plan.Selected.Count)
        {
            details.Add($"limited to {plan.Selected.Count} of {plan.CandidateCount} candidates");
        }

        if (plan.SkippedUnsafe != 0)
        {
            details.Add($"{plan.SkippedUnsafe} symlink/sensitive entries skipped");
        }

        if (incomplete)
        {
            details.Add("result is incomplete because scan/time/count budgets were reached");
        }

        return converted == 0 && failed != 0
            ? ToolExecutionResult.Failed("Batch conversion completed without successful outputs.", string.Join("; ", details))
            : ToolExecutionResult.Success($"Batch conversion finished in {Path.GetFileName(plan.Folder!)}.", string.Join("; ", details));
    }

    private static async Task<BatchPlan> BuildPlanAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var root = RequireRoot(request);
        string folder;
        var sourceFormat = "." + RequiredString(request, "source_format").Trim().TrimStart('.').ToLowerInvariant();
        var targetFormat = "." + RequiredString(request, "target_format").Trim().TrimStart('.').ToLowerInvariant();
        if (!InputFormats.Contains(sourceFormat))
        {
            return BatchPlan.Failure(null, "Batch input is limited to TXT/MD/CSV/DOCX/XLSX/RTF/PPTX.");
        }

        if (!OutputFormats.Contains(targetFormat))
        {
            return BatchPlan.Failure(null, "Batch output is limited to real TXT/DOCX/XLSX/PPTX/RTF/PDF encoders; legacy Office output is honestly not implemented yet.");
        }

        if (sourceFormat.Equals(targetFormat, StringComparison.OrdinalIgnoreCase))
        {
            return BatchPlan.Failure(null, "Source and target conversion formats are the same.");
        }

        try
        {
            folder = SafePathResolver.ResolveWithin(root, RequiredString(request, "folder"), mustExist: true);
            if (!Directory.Exists(folder) || File.Exists(folder))
            {
                return BatchPlan.Failure(folder, "Batch conversion folder is not an ordinary existing directory.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or ArtasException)
        {
            return BatchPlan.Failure(null, ex.Message);
        }

        var scan = await ScanCandidatesAsync(folder, sourceFormat, cancellationToken).ConfigureAwait(false);
        if (scan.Error is not null)
        {
            return BatchPlan.Failure(folder, scan.Error);
        }

        if (scan.Candidates.Count == 0)
        {
            return BatchPlan.Failure(folder, $"Folder contains no direct-child {sourceFormat} files for batch conversion.");
        }

        var limit = ReadLimit(request);
        var selected = scan.Candidates.Take(limit).ToList();
        var collisions = 0;
        var fingerprintBuilder = new StringBuilder();
        foreach (var source in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var info = new FileInfo(source);
            info.Refresh();
            var target = Path.ChangeExtension(source, targetFormat);
            var occupied = PathOccupied(target);
            if (occupied)
            {
                collisions++;
            }

            fingerprintBuilder.Append(Path.GetFileName(source)).Append('|')
                .Append(info.Length).Append('|')
                .Append(info.LastWriteTimeUtc.Ticks).Append('|')
                .Append(occupied ? '1' : '0').Append('\n');
        }

        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprintBuilder.ToString()))).ToLowerInvariant();
        return new BatchPlan(folder, sourceFormat, targetFormat, selected, scan.Candidates.Count, scan.Incomplete, scan.SkippedUnsafe, collisions, fingerprint, null);
    }

    private static async Task<CandidateScan> ScanCandidatesAsync(string folder, string sourceFormat, CancellationToken cancellationToken)
    {
        var scanned = 0;
        var skippedUnsafe = 0;
        var incomplete = false;
        var names = new List<string>();
        var deadline = DateTime.UtcNow + ScanBudget;
        try
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(folder))
            {
                cancellationToken.ThrowIfCancellationRequested();
                scanned++;
                if (scanned > ScanMaxEntries || DateTime.UtcNow >= deadline)
                {
                    incomplete = true;
                    break;
                }

                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    if (Path.GetExtension(path).Equals(sourceFormat, StringComparison.OrdinalIgnoreCase))
                    {
                        skippedUnsafe++;
                    }

                    continue;
                }

                if ((attributes & FileAttributes.Directory) != 0 || !Path.GetExtension(path).Equals(sourceFormat, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (SensitivePathGuard.GetReason(path) is not null)
                {
                    skippedUnsafe++;
                    continue;
                }

                names.Add(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new CandidateScan([], true, skippedUnsafe + 1, "Folder scan could not be completed safely.");
        }

        names.Sort(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        return new CandidateScan(names, incomplete, skippedUnsafe, null);
    }

    private static int ReadLimit(ToolExecutionRequest request)
    {
        if (!request.Intent.Arguments.TryGetValue("limit", out var value))
        {
            return 20;
        }

        var number = value switch
        {
            int integer => integer,
            long integer when integer is >= int.MinValue and <= int.MaxValue => (int)integer,
            _ => 20,
        };
        return Math.Clamp(number, 1, MaxFiles);
    }

    private sealed record CandidateScan(List<string> Candidates, bool Incomplete, int SkippedUnsafe, string? Error);

    private sealed record BatchPlan(
        string? Folder,
        string SourceFormat,
        string TargetFormat,
        List<string> Selected,
        int CandidateCount,
        bool Incomplete,
        int SkippedUnsafe,
        int Collisions,
        string? Fingerprint,
        string? Error)
    {
        public static BatchPlan Failure(string? folder, string error) => new(folder, string.Empty, string.Empty, [], 0, false, 0, 0, null, error);
    }
}
