using Artas.Automation.Contracts;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class ListWindowElementsToolAction(IWindowController windowController, IWindowElementInspector elementInspector, IForegroundWindowTracker? foregroundTracker = null) : IToolAction
{
    private const int MaxDisplayedElements = 80;

    public ToolDefinition Definition { get; } = new("list_window_elements", "List visible named accessibility elements of a native window locally.", ToolRiskLevel.ReadOnly, false, false, false);

    public async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!TryReadArguments(request, out var title, out _, out var argumentError))
        {
            return ToolValidationResult.Blocked(argumentError!);
        }

        try
        {
            var windows = await windowController.ListWindowsAsync(cancellationToken).ConfigureAwait(false);
            return ResolveWindow(windows, title, out var window, out var error)
                ? ToolValidationResult.Allowed(window!.Title)
                : ToolValidationResult.Blocked(error!);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return ToolValidationResult.Blocked(ex.Message);
        }
    }

    public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!TryReadArguments(request, out var title, out var maxItems, out var argumentError))
        {
            return ToolExecutionResult.Blocked(argumentError!);
        }

        try
        {
            var windows = await windowController.ListWindowsAsync(cancellationToken).ConfigureAwait(false);
            if (!ResolveWindow(windows, title, out var window, out var error))
            {
                return ToolExecutionResult.Blocked(error!);
            }

            WindowGeometry? geometry = null;
            try
            {
                geometry = await windowController.GetWindowGeometryAsync(window!.Id, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
            {
            }

            var inspection = await elementInspector.InspectWindowAsync(window!, geometry, cancellationToken).ConfigureAwait(false);
            var windowTitle = ExternalTextSanitizer.SanitizeSingleLine(window!.Title, 160);
            if (inspection.Status == WindowElementInspectionStatus.Unavailable)
            {
                return ToolExecutionResult.Failed(
                    "Просмотр элементов интерфейса недоступен в текущей сессии.",
                    "Системный accessibility API не ответил; это локальная ошибка интеграции, без отправки данных наружу.");
            }

            if (inspection.Status == WindowElementInspectionStatus.NoMatchingAccessibleWindow)
            {
                return ToolExecutionResult.Failed(
                    $"Accessibility API не смог сопоставить окно «{windowTitle}» с деревом доступности.",
                    "Приложение может не публиковать accessibility tree, либо его окно не совпало по id, заголовку и геометрии. Координатный fallback здесь не используется.");
            }

            var useful = inspection.Elements;
            if (useful.Count == 0)
            {
                return ToolExecutionResult.Success($"Accessibility API не вернул видимых именованных элементов для окна «{windowTitle}».", inspection.ScanTruncated ? "Дерево интерфейса было усечено по безопасному лимиту." : null);
            }

            var shown = useful.Take(maxItems).ToArray();
            var lines = new List<string> { $"Элементы окна «{windowTitle}» ({shown.Length} из {useful.Count}):" };
            foreach (var element in shown)
            {
                var flags = new List<string>();
                if (!element.Enabled)
                {
                    flags.Add("отключён");
                }

                if (element.Offscreen)
                {
                    flags.Add("вне видимой области");
                }

                if (!element.StateKnown)
                {
                    flags.Add("состояние неизвестно");
                }

                var suffix = flags.Count == 0 ? string.Empty : " — " + string.Join(", ", flags);
                lines.Add($"- «{element.Name}» [{element.Role}]{suffix}");
            }

            if (useful.Count > shown.Length)
            {
                lines.Add($"… ещё {useful.Count - shown.Length} не показано из-за лимита.");
            }

            if (inspection.ScanTruncated)
            {
                lines.Add("Дерево интерфейса усечено по безопасному лимиту; список неполный.");
            }

            lines.Add("Для клика используй точное видимое имя элемента; координаты напрямую не используются.");
            return ToolExecutionResult.Success(lines[0], string.Join('\n', lines.Skip(1)));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ToolExecutionResult.Cancelled();
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return ToolExecutionResult.Failed("Не удалось просмотреть элементы окна.", ex.Message);
        }
    }

    private bool ResolveWindow(IReadOnlyList<WindowInfo> windows, string title, out WindowInfo? window, out string? error)
    {
        if (title.Length != 0)
        {
            return WindowTargetResolver.TryResolveByTitle(windows, title, out window, out error);
        }

        if (foregroundTracker is null)
        {
            window = null;
            error = "No window title was supplied and foreground-window tracking is unavailable.";
            return false;
        }

        return WindowTargetResolver.TryResolveTrackedExternal(foregroundTracker, windows, out window, out error);
    }

    private static bool TryReadArguments(ToolExecutionRequest request, out string title, out int maxItems, out string? error)
    {
        title = string.Empty;
        maxItems = 60;
        error = null;
        if (!request.Intent.Arguments.TryGetValue("window_title", out var raw) || raw?.ToString() is not { } suppliedTitle || string.IsNullOrWhiteSpace(suppliedTitle))
        {
            error = "Требуется название окна.";
            return false;
        }

        title = suppliedTitle.Trim();
        if (!request.Intent.Arguments.TryGetValue("max_items", out var rawLimit) || rawLimit is null)
        {
            return true;
        }

        if (rawLimit is int integer)
        {
            maxItems = Math.Clamp(integer, 1, MaxDisplayedElements);
            return true;
        }

        if (int.TryParse(rawLimit.ToString(), out integer))
        {
            maxItems = Math.Clamp(integer, 1, MaxDisplayedElements);
            return true;
        }

        error = "max_items должен быть целым числом.";
        return false;
    }
}
