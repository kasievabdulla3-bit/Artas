using Artas.Automation.Contracts;
using Artas.Core.Security;

namespace Artas.Automation;

public sealed class SemanticScreenContextProvider(
    IWindowController windowController,
    IWindowElementInspector elementInspector,
    IForegroundWindowTracker? foregroundWindowTracker = null,
    IWindowStackingOrderProvider? stackingOrderProvider = null,
    int? ownProcessId = null) : ISemanticScreenContextProvider
{
    public async Task<ScreenSemanticSnapshot> CaptureAsync(int maxElements, CancellationToken cancellationToken)
    {
        maxElements = Math.Clamp(maxElements, 1, 40);
        IReadOnlyList<WindowInfo> windows;
        try
        {
            windows = await windowController.ListWindowsAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsNonFatalCaptureException(ex))
        {
            return Unavailable(null, ex.Message);
        }

        var tracked = foregroundWindowTracker?.LastExternalWindow;
        var target = tracked is null ? null : windows.FirstOrDefault(window => string.Equals(window.Id, tracked.Id, StringComparison.Ordinal) && window.ProcessId != ownProcessId && window.Desktop >= 0);
        var usedLastExternal = target is not null;
        target ??= windows.FirstOrDefault(window => window.IsActive && window.ProcessId != ownProcessId && window.Desktop >= 0);
        var usedStackingFallback = false;
        if (target is null && stackingOrderProvider is not null)
        {
            IReadOnlyList<string> stackingOrder;
            try
            {
                stackingOrder = await stackingOrderProvider.ListWindowIdsInStackingOrderAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (IsNonFatalCaptureException(ex))
            {
                stackingOrder = [];
            }

            for (var index = stackingOrder.Count - 1; index >= 0; index--)
            {
                var candidate = windows.FirstOrDefault(window => string.Equals(window.Id, stackingOrder[index], StringComparison.Ordinal));
                if (candidate is not null && candidate.ProcessId != ownProcessId && candidate.Desktop >= 0)
                {
                    target = candidate;
                    usedStackingFallback = true;
                    break;
                }
            }
        }

        if (target is null)
        {
            return Unavailable(null, "No external native window is available for semantic inspection.");
        }

        WindowGeometry? geometry = null;
        try
        {
            geometry = await windowController.GetWindowGeometryAsync(target.Id, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsNonFatalCaptureException(ex))
        {
        }

        WindowElementInspection inspection;
        try
        {
            inspection = await elementInspector.InspectWindowAsync(target, geometry, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsNonFatalCaptureException(ex))
        {
            return Unavailable(target.Title, ex.Message);
        }

        if (inspection.Status != WindowElementInspectionStatus.Success)
        {
            return Unavailable(target.Title, inspection.Diagnostic ?? inspection.Status.ToString());
        }

        var visible = inspection.Elements.Where(element => !element.Offscreen).ToArray();
        var selected = visible
            .Select((element, index) => (Element: element, Index: index))
            .OrderBy(item => RolePriority(item.Element.Role))
            .ThenBy(item => item.Index)
            .Take(maxElements)
            .Select(item => new ScreenSemanticElement(
                ExternalTextSanitizer.SanitizeSingleLine(SecretTextRedactor.Redact(item.Element.Name), 120),
                ExternalTextSanitizer.SanitizeSingleLine(item.Element.Role, 40),
                item.Element.Enabled,
                item.Element.Value is null ? null : ExternalTextSanitizer.SanitizeSingleLine(SecretTextRedactor.Redact(item.Element.Value), 120)))
            .ToArray();
        return new ScreenSemanticSnapshot(true, ExternalTextSanitizer.SanitizeSingleLine(SecretTextRedactor.Redact(target.Title), 180), null, selected, visible.Length, inspection.ScanTruncated || visible.Length > selected.Length, usedLastExternal, usedStackingFallback);
    }

    private static bool IsNonFatalCaptureException(Exception ex) =>
        ex is not OutOfMemoryException and not AccessViolationException;

    private static ScreenSemanticSnapshot Unavailable(string? title, string? diagnostic) =>
        new(false,
            string.IsNullOrWhiteSpace(title) ? null : ExternalTextSanitizer.SanitizeSingleLine(SecretTextRedactor.Redact(title), 180),
            ExternalTextSanitizer.SanitizeSingleLine(diagnostic ?? "semantic inspection unavailable", 180),
            [],
            0,
            false,
            false);

    private static int RolePriority(string role) => role.ToLowerInvariant() switch
    {
        "push-button" or "button" or "toggle-button" or "radio-button" or "radiobutton" or "check-box" or "checkbox" or "menu-item" or "menuitem" or "link" or "hyperlink" or "tab" or "tabitem" => 0,
        "entry" or "edit" or "text" or "password-text" or "combo-box" or "combobox" or "spin-button" or "spinner" or "slider" or "search-box" => 1,
        "label" or "static" or "heading" or "list-item" or "listitem" or "tree-item" or "treeitem" or "table-cell" or "cell" or "document" => 2,
        _ => 3,
    };
}
