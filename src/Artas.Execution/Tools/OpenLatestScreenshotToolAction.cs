using System.ComponentModel;
using Artas.Core.Paths;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class OpenLatestScreenshotToolAction(IDesktopLauncher launcher) : IToolAction
{
    public ToolDefinition Definition { get; } = new("open_latest_screenshot", "Open the newest screenshot in the user's Pictures/Screenshots folder.", ToolRiskLevel.ExternalEffect, false, false, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(launcher.CanOpenPaths
            ? ToolValidationResult.Allowed()
            : ToolValidationResult.Blocked("Системное открытие файлов недоступно на этом рабочем столе."));

    public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var latest = FindLatest();
            if (latest is null)
            {
                return Task.FromResult(ToolExecutionResult.Blocked("Скриншоты в папке «Изображения/Screenshots» не найдены."));
            }

            launcher.OpenPath(latest);
            return Task.FromResult(ToolExecutionResult.Success($"Открыл последний скриншот: {latest}"));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult(ToolExecutionResult.Cancelled());
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(ToolExecutionResult.Failed("Не удалось открыть последний скриншот.", ex.Message));
        }
    }

    private static string? FindLatest()
    {
        if (!KnownUserFolders.TryResolveKnownFolder("pictures", out var pictures) || pictures is null)
        {
            return null;
        }

        var directory = Path.Combine(pictures, "Screenshots");
        if (!Directory.Exists(directory))
        {
            return null;
        }

        return Directory.EnumerateFiles(directory, "*.png", SearchOption.TopDirectoryOnly)
            .Where(path => Path.GetFileName(path).StartsWith("artas_", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(path).StartsWith("screenshot", StringComparison.OrdinalIgnoreCase))
            .Select(path =>
            {
                try
                {
                    return (Path: path, Ticks: File.GetLastWriteTimeUtc(path).Ticks);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return (Path: path, Ticks: 0L);
                }
            })
            .Where(item => item.Ticks != 0)
            .OrderByDescending(item => item.Ticks)
            .Select(item => item.Path)
            .FirstOrDefault();
    }
}
