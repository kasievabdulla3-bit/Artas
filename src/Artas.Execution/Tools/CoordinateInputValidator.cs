using Artas.Automation.Contracts;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

internal static class CoordinateInputValidator
{
    public static async Task<CoordinateInputValidation> ValidateAsync(ToolExecutionRequest request, IWindowController windowController, CancellationToken cancellationToken, string xKey = "x", string yKey = "y")
    {
        if (!TryReadCoordinate(request, xKey, out var x) || !TryReadCoordinate(request, yKey, out var y))
        {
            return CoordinateInputValidation.Invalid("Cursor coordinates must be integers in the native coordinate range.");
        }

        if (!TryReadWindowTitle(request, out var windowTitle, out var titleError))
        {
            return CoordinateInputValidation.Invalid(titleError!);
        }

        if (windowTitle is not null)
        {
            return await ValidateWindowBoundAsync(windowController, windowTitle, x, y, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            if (windowController is ICoordinateSpaceProvider coordinateSpaceProvider)
            {
                var coordinateSpace = await coordinateSpaceProvider.GetCoordinateSpaceAsync(cancellationToken).ConfigureAwait(false);
                if (coordinateSpace.Monitors.Count == 0)
                {
                    return CoordinateInputValidation.Invalid("Native display topology is unavailable: xrandr exposed no active monitors.");
                }

                var monitor = coordinateSpace.FindContaining(x, y);
                if (monitor is null)
                {
                    return CoordinateInputValidation.Invalid($"Cursor coordinates are outside the verified display topology {coordinateSpace.DisplayEvidence}.");
                }

                return new CoordinateInputValidation(
                    x,
                    y,
                    null,
                    $"display {monitor.Evidence} within {coordinateSpace.DisplayEvidence}",
                    coordinateSpace.CanonicalEvidence,
                    null,
                    null);
            }

            var area = await windowController.GetPrimaryWorkAreaAsync(cancellationToken).ConfigureAwait(false);
            if (x < area.X || y < area.Y || x >= (long)area.X + area.Width || y >= (long)area.Y + area.Height)
            {
                return CoordinateInputValidation.Invalid($"Cursor coordinates are outside the verified work area {area.X},{area.Y} {area.Width}x{area.Height}.", area);
            }

            var evidence = $"workarea {area.X},{area.Y} {area.Width}x{area.Height}";
            return new CoordinateInputValidation(
                x,
                y,
                null,
                evidence,
                $"workarea|{area.X}|{area.Y}|{area.Width}|{area.Height}",
                area,
                null);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return CoordinateInputValidation.Invalid(ex.Message);
        }
    }

    public static async Task<string?> ValidateOcclusionAsync(IWindowController windowController, WindowBindingEvidence? binding, int startX, int startY, int endX, int endY, CancellationToken cancellationToken)
    {
        if (binding is null)
        {
            return null;
        }

        if (windowController is not IWindowOcclusionInspector occlusionInspector)
        {
            return "Managed-window visibility cannot be verified by this window backend; no window-bound input was injected.";
        }

        WindowOcclusionResult result;
        try
        {
            var target = new WindowInfo(binding.WindowId, binding.Desktop, binding.Host, binding.Title, false, binding.ProcessId);
            result = await occlusionInspector.InspectSegmentAsync(target, startX, startY, endX, endY, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return $"Managed-window visibility of the bound input path could not be proven: {ex.Message} No input was injected.";
        }

        if (!result.IsAvailable)
        {
            return $"Managed-window visibility of the bound input path could not be proven: {result.Diagnostic ?? "unknown stacking-state failure"} No input was injected.";
        }

        return result.IsVisible
            ? null
            : $"The bound input path is covered by managed {result.BlockingWindowEvidence ?? "window"}; no input was injected.";
    }

    public static string VisibilityCaveat(WindowBindingEvidence? binding) =>
        binding is null
            ? string.Empty
            : " Managed-window occlusion validation passed for the approved input path; override-redirect, transparent or shaped regions cannot be fully proven.";

    public static async Task<string> PostInjectionFocusEvidenceAsync(IWindowController windowController, WindowBindingEvidence? binding, CancellationToken cancellationToken)
    {
        if (binding is null)
        {
            return string.Empty;
        }

        IReadOnlyList<WindowInfo> windows;
        try
        {
            windows = await windowController.ListWindowsAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return " Post-injection focus verification is unavailable: " + ExternalTextSanitizer.SanitizeSingleLine(SecretTextRedactor.Redact(ex.Message), 240);
        }

        var target = windows.FirstOrDefault(window => string.Equals(window.Id, binding.WindowId, StringComparison.Ordinal));
        if (target is null)
        {
            return " Post-injection focus verification is inconclusive because the bound window is no longer listed.";
        }

        var active = windows.FirstOrDefault(window => window.IsActive);
        if (active is null)
        {
            return " Post-injection focus verification is inconclusive because the window backend reported no active managed window.";
        }

        if (string.Equals(active.Id, binding.WindowId, StringComparison.Ordinal))
        {
            return " Post-injection verification: the bound window is the active managed window.";
        }

        var activeTitle = ExternalTextSanitizer.SanitizeSingleLine(SecretTextRedactor.Redact(active.Title), 120);
        return $" Post-injection evidence: focus is now on '{activeTitle}' [{active.Id}], not the bound window; this may be the legitimate effect of the input or an external focus change.";
    }

    public static async Task<string?> ActivateBindingAsync(IWindowController windowController, WindowBindingEvidence binding, CancellationToken cancellationToken)
    {
        try
        {
            return await windowController.ActivateWindowAsync(binding.WindowId, cancellationToken).ConfigureAwait(false)
                ? null
                : $"The bound window '{binding.DisplayTitle}' could not be activated and verified as the active window; no input was injected.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return $"The bound window '{binding.DisplayTitle}' could not be activated: {ex.Message} No input was injected.";
        }
    }

    private static async Task<CoordinateInputValidation> ValidateWindowBoundAsync(IWindowController windowController, string windowTitle, int x, int y, CancellationToken cancellationToken)
    {
        try
        {
            var windows = await windowController.ListWindowsAsync(cancellationToken).ConfigureAwait(false);
            if (!WindowTargetResolver.TryResolveByTitle(windows, windowTitle, out var window, out var resolveError) || window is null)
            {
                return CoordinateInputValidation.Invalid(resolveError ?? "The requested window could not be resolved.");
            }

            var geometry = await windowController.GetWindowGeometryAsync(window.Id, cancellationToken).ConfigureAwait(false);
            if (geometry is null || geometry.Width <= 0 || geometry.Height <= 0)
            {
                return CoordinateInputValidation.Invalid($"The bound window '{window.Title}' does not expose valid native geometry.");
            }

            if (x < geometry.X || y < geometry.Y || x >= (long)geometry.X + geometry.Width || y >= (long)geometry.Y + geometry.Height)
            {
                return CoordinateInputValidation.Invalid($"Cursor coordinates {x},{y} are outside the bound window '{window.Title}' geometry {geometry.X},{geometry.Y} {geometry.Width}x{geometry.Height}.");
            }

            var binding = new WindowBindingEvidence(window.Id, window.Desktop, window.Host, window.Title, window.ProcessId, geometry);
            return new CoordinateInputValidation(x, y, null, binding.DisplayEvidence, binding.CanonicalEvidence, null, binding);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return CoordinateInputValidation.Invalid(ex.Message);
        }
    }

    private static bool TryReadWindowTitle(ToolExecutionRequest request, out string? title, out string? error)
    {
        title = null;
        error = null;
        if (!request.Intent.Arguments.TryGetValue("window_title", out var raw))
        {
            return true;
        }

        var candidate = raw?.ToString()?.Trim();
        if (string.IsNullOrWhiteSpace(candidate) || candidate.Length > 200 || candidate.Any(char.IsControl))
        {
            error = "Optional window_title must be 1-200 visible characters when present.";
            return false;
        }

        title = candidate;
        return true;
    }

    private static bool TryReadCoordinate(ToolExecutionRequest request, string key, out int value)
    {
        value = 0;
        if (!request.Intent.Arguments.TryGetValue(key, out var raw))
        {
            return false;
        }

        switch (raw)
        {
            case int integer:
                value = integer;
                return true;
            case long integer when integer is >= int.MinValue and <= int.MaxValue:
                value = (int)integer;
                return true;
            default:
                return int.TryParse(raw?.ToString(), out value);
        }
    }

    internal sealed record CoordinateInputValidation(int X, int Y, string? Error, string? BoundaryEvidence, string? CanonicalBoundaryEvidence, WindowWorkArea? Area, WindowBindingEvidence? Binding)
    {
        public static CoordinateInputValidation Invalid(string error, WindowWorkArea? area = null) => new(0, 0, error, null, null, area, null);
    }

    internal sealed record WindowBindingEvidence(string WindowId, int Desktop, string Host, string Title, int? ProcessId, WindowGeometry Geometry)
    {
        public string DisplayTitle { get; } = ExternalTextSanitizer.SanitizeSingleLine(SecretTextRedactor.Redact(Title), 160);

        public string DisplayEvidence =>
            $"window '{DisplayTitle}' [{WindowId}; desktop {Desktop}; host {ExternalTextSanitizer.SanitizeSingleLine(Host, 80)}; pid {(ProcessId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown")}; geometry {Geometry.X},{Geometry.Y} {Geometry.Width}x{Geometry.Height}]";

        public string CanonicalEvidence =>
            "window|id=" + WindowId
            + "|desktop=" + Desktop.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "|host=" + LengthPrefixed(Host)
            + "|pid=" + (ProcessId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown")
            + "|title=" + LengthPrefixed(Title)
            + "|geometry=" + Geometry.X.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "," + Geometry.Y.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "," + Geometry.Width.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "," + Geometry.Height.ToString(System.Globalization.CultureInfo.InvariantCulture);

        private static string LengthPrefixed(string value) =>
            value.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + value;
    }
}
