using System.ComponentModel;
using Artas.Core.Paths;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class OpenLatestPresentationToolAction(IDesktopLauncher launcher) : IToolAction
{
    private const int MaxScannedEntries = 1000;
    private static readonly string[] ScanFolderKeys = ["desktop", "documents", "downloads"];

    public ToolDefinition Definition { get; } = new("open_latest_presentation", "Open the newest PPTX presentation in the user's Desktop, Documents or Downloads with a bounded scan.", ToolRiskLevel.ExternalEffect, false, false, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!launcher.CanOpenPaths)
        {
            return Task.FromResult(ToolValidationResult.Blocked("Системное открытие файлов недоступно на этом рабочем столе."));
        }

        return Task.FromResult(ToolValidationResult.Allowed());
    }

    public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var latest = FindLatest(request.TrustedRoot?.OperatorFolders, cancellationToken);
            if (latest is null)
            {
                return Task.FromResult(ToolExecutionResult.Blocked("Готовая PPTX-презентация в папках «Рабочий стол», «Документы» и «Загрузки» не найдена."));
            }

            launcher.OpenPath(latest);
            return Task.FromResult(ToolExecutionResult.Success($"Открыл последнюю презентацию: {latest}"));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult(ToolExecutionResult.Cancelled());
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(ToolExecutionResult.Failed("Не удалось открыть последнюю презентацию.", ex.Message));
        }
    }

    private static string? FindLatest(IReadOnlyList<string>? allowed, CancellationToken cancellationToken)
    {
        var roots = allowed ?? ScanFolderKeys
            .Select(key => KnownUserFolders.TryResolveKnownFolder(key, out var folder) ? folder : null)
            .Where(folder => !string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var scanned = 0;
        string? latest = null;
        var latestTicks = 0L;
        foreach (var root in roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var file in EnumerateBounded(root!, cancellationToken))
            {
                if (++scanned > MaxScannedEntries)
                {
                    break;
                }

                if (Path.GetFileName(file).StartsWith("~$", StringComparison.Ordinal) || !file.EndsWith(".pptx", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    var ticks = File.GetLastWriteTimeUtc(file).Ticks;
                    if (latest is null || ticks > latestTicks)
                    {
                        latest = file;
                        latestTicks = ticks;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }

        return latest;
    }

    private static IEnumerable<string> EnumerateBounded(string root, CancellationToken cancellationToken)
    {
        var pending = new Stack<(string Path, int Depth)>();
        pending.Push((root, 0));
        while (pending.Count != 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (directory, depth) = pending.Pop();
            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(directory).Take(300).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                if (File.Exists(entry))
                {
                    yield return entry;
                }
                else if (depth < 2 && Directory.Exists(entry))
                {
                    try
                    {
                        if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) == 0)
                        {
                            pending.Push((entry, depth + 1));
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                    }
                }
            }
        }
    }
}
