using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Artas.Automation.Contracts;
using Artas.Core.Security;

namespace Artas.Automation.Windows;

public sealed class WindowsUiaWindowElementInspector : IWindowElementInspector
{
    private const int MaxElements = 120;
    private const int MaxOutputChars = 400000;
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromMilliseconds(5500);
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    internal static readonly string PowerShellPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");

    private const string ScriptTemplate = """
        $ErrorActionPreference = 'Stop'
        [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
        Add-Type -Namespace ArtasUiaDpi -Name NativeMethods -MemberDefinition '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetProcessDPIAware();'
        [void][ArtasUiaDpi.NativeMethods]::SetProcessDPIAware()
        $handle = HANDLE_VALUE
        $pidValue = PID_VALUE
        $maxElements = MAX_ELEMENTS
        $script:truncated = $false
        $script:items = @()
        Add-Type -AssemblyName UIAutomationClient
        Add-Type -AssemblyName UIAutomationTypes
        function Get-UiaFallbackRuntimeId([string]$name, [string]$automationId, [int]$x, [int]$y) {
            $identity = $name + '|' + $automationId + '|' + $x.ToString([System.Globalization.CultureInfo]::InvariantCulture) + ',' + $y.ToString([System.Globalization.CultureInfo]::InvariantCulture)
            [int64]$hash = 17
            foreach ($character in $identity.ToCharArray()) { $hash = (($hash * 31) + [int][char]$character) % 1999999999 }
            return '9' + $hash.ToString([System.Globalization.CultureInfo]::InvariantCulture)
        }
        function Scan-UiaElement($element, [int]$depth) {
            if ($script:items.Count -ge $maxElements -or $depth -gt 18) { $script:truncated = $true; return }
            try { $current = $element.Current } catch { return }
            $name = [string]$current.Name
            $automationIdProbe = [string]$current.AutomationId
            if ($name.Length -gt 0 -or $automationIdProbe.Length -gt 0) {
                $controlType = $current.ControlType
                $rect = $current.BoundingRectangle
                $runtimeId = ''
                try { $runtimeId = (($element.GetRuntimeId() | ForEach-Object { $_.ToString([System.Globalization.CultureInfo]::InvariantCulture) }) -join '-') } catch {}
                if ($runtimeId.Length -eq 0) { $runtimeId = Get-UiaFallbackRuntimeId $name $automationIdProbe ([int]$rect.X) ([int]$rect.Y) }
                $canInvoke = $false
                try {
                    $invokeProbe = $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
                    $canInvoke = $null -ne $invokeProbe
                } catch {}
                $value = ''
                try {
                    $valueProbe = $element.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
                    if ($null -ne $valueProbe) { $value = [string]$valueProbe.Current.Value }
                } catch {}
                if ($value.Length -gt 160) { $value = $value.Substring(0, 160) }
                $noiseType = ($controlType -eq [System.Windows.Automation.ControlType]::Image)
                if ($noiseType -and -not $canInvoke -and $value.Length -eq 0 -and $depth -gt 5) {
                    if ($script:items.Count -ge $maxElements -or $depth -ge 18) { $script:truncated = $true; return }
                    try { $noiseChild = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetFirstChild($element) } catch { return }
                    $noiseGuard = 0
                    while ($null -ne $noiseChild -and $noiseGuard -lt 100) {
                        Scan-UiaElement $noiseChild ($depth + 1)
                        if ($script:items.Count -ge $maxElements) { $script:truncated = $true; break }
                        try { $noiseChild = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetNextSibling($noiseChild) } catch { $noiseChild = $null }
                        $noiseGuard++
                    }
                    if ($noiseGuard -ge 100) { $script:truncated = $true }
                    return
                }
                $automationId = $automationIdProbe
                if ($name.Length -eq 0) { $name = $automationId }
                if ($name.Length -gt 120) { $name = $name.Substring(0, 120) }
                if ($automationId.Length -gt 120) { $automationId = $automationId.Substring(0, 120) }
                $script:items += [pscustomobject]@{
                    name = $name
                    automationId = $automationId
                    role = [string]$current.ControlType.ProgrammaticName
                    enabled = [bool]$current.IsEnabled
                    offscreen = [bool]$current.IsOffscreen
                    x = [int]$rect.X
                    y = [int]$rect.Y
                    width = [int]$rect.Width
                    height = [int]$rect.Height
                    id = $runtimeId
                    canInvoke = $canInvoke
                    value = $value
                }
            }
            if ($script:items.Count -ge $maxElements -or $depth -ge 18) { $script:truncated = $true; return }
            try { $child = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetFirstChild($element) } catch { return }
            $guard = 0
            while ($null -ne $child -and $guard -lt 100) {
                Scan-UiaElement $child ($depth + 1)
                if ($script:items.Count -ge $maxElements) { $script:truncated = $true; break }
                try { $child = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetNextSibling($child) } catch { $child = $null }
                $guard++
            }
            if ($guard -ge 100) { $script:truncated = $true }
        }
        $root = [System.Windows.Automation.AutomationElement]::RootElement
        $windowCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Window)
        $windows = $root.FindAll([System.Windows.Automation.TreeScope]::Children, $windowCondition)
        $target = $null
        foreach ($candidate in $windows) {
            if ([int64]$candidate.Current.NativeWindowHandle -eq $handle) { $target = $candidate; break }
        }
        if ($null -eq $target -and $pidValue -gt 0) {
            foreach ($candidate in $windows) {
                if ($candidate.Current.ProcessId -eq $pidValue) { $target = $candidate; break }
            }
        }
        $matched = $null -ne $target
        if ($matched) { Scan-UiaElement $target 1 }
        [pscustomobject]@{ matched = $matched; truncated = $script:truncated; elements = @($script:items) } | ConvertTo-Json -Compress -Depth 5
        """;

    public async Task<WindowElementInspection> InspectWindowAsync(WindowInfo window, WindowGeometry? geometry, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new WindowElementInspection(WindowElementInspectionStatus.Unavailable, [], false, "Windows UI Automation is available only on Windows.");
        }

        if (!File.Exists(PowerShellPath))
        {
            return new WindowElementInspection(WindowElementInspectionStatus.Unavailable, [], false, "Windows PowerShell is unavailable.");
        }

        var handle = ParseWindowHandle(window.Id).ToInt64();
        var processId = window.ProcessId ?? 0;
        var script = ScriptTemplate
            .Replace("HANDLE_VALUE", handle.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("PID_VALUE", processId.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("MAX_ELEMENTS", MaxElements.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        try
        {
            var output = await RunPowerShellAsync(script, cancellationToken).ConfigureAwait(false);
            var result = JsonSerializer.Deserialize<UiaInspectionJson>(output, JsonOptions);
            if (result is null)
            {
                return new WindowElementInspection(WindowElementInspectionStatus.Unavailable, [], false, "Windows UI Automation returned invalid JSON.");
            }

            if (!result.Matched)
            {
                return new WindowElementInspection(WindowElementInspectionStatus.NoMatchingAccessibleWindow, [], false, "No Windows UI Automation window matched the native window handle or process.");
            }

            var elements = (result.Elements ?? [])
                .Where(element => !string.IsNullOrWhiteSpace(element.Name))
                .Select(element => new WindowElementInfo(
                    ExternalTextSanitizer.SanitizeSingleLine(element.Name!, 120),
                    NormalizeRole(element.Role),
                    element.Enabled,
                    element.Offscreen,
                    true,
                    element.Width > 0 && element.Height > 0,
                    element.X,
                    element.Y,
                    element.Width,
                    element.Height,
                    new AccessibilityObjectReference("windows-uia", EncodeReference(handle, element.Id, element.CanInvoke)),
                    string.IsNullOrWhiteSpace(element.Value) ? null : SecretTextRedactor.Redact(ExternalTextSanitizer.SanitizeSingleLine(element.Value, 160))))
                .Take(MaxElements)
                .ToArray();
            return new WindowElementInspection(WindowElementInspectionStatus.Success, elements, result.Truncated);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or JsonException or Win32Exception or IOException)
        {
            return new WindowElementInspection(WindowElementInspectionStatus.Unavailable, [], false, ex.GetType().Name);
        }
    }

    private static string EncodeReference(long handle, string? runtimeId, bool canInvoke)
    {
        if (string.IsNullOrWhiteSpace(runtimeId) || runtimeId.Length > 180 || !runtimeId.All(character => char.IsDigit(character) || character == '-'))
        {
            return ExternalTextSanitizer.SanitizeSingleLine(runtimeId ?? "unknown", 240);
        }

        return handle.ToString("x", CultureInfo.InvariantCulture) + "|" + runtimeId + "|" + (canInvoke ? "invoke" : "noinvoke");
    }

    internal static bool TryDecodeReference(AccessibilityObjectReference reference, out long handle, out string runtimeId)
    {
        handle = 0;
        runtimeId = string.Empty;
        if (!string.Equals(reference.BusName, "windows-uia", StringComparison.Ordinal))
        {
            return false;
        }

        var parts = reference.Path.Split('|');
        if (parts.Length != 3 || !long.TryParse(parts[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out handle) || parts[1].Length == 0 || parts[1].Length > 180 || !parts[1].All(character => char.IsDigit(character) || character == '-'))
        {
            return false;
        }

        runtimeId = parts[1];
        return true;
    }

    private static string NormalizeRole(string? role)
    {
        var value = ExternalTextSanitizer.SanitizeSingleLine(role ?? "unknown", 60);
        const string prefix = "ControlType.";
        return value.StartsWith(prefix, StringComparison.Ordinal) ? value[prefix.Length..] : value;
    }

    internal static async Task<string> RunPowerShellAsync(string script, CancellationToken cancellationToken)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = PowerShellPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true,
        };
        process.StartInfo.ArgumentList.Add("-NoProfile");
        process.StartInfo.ArgumentList.Add("-NonInteractive");
        process.StartInfo.ArgumentList.Add("-ExecutionPolicy");
        process.StartInfo.ArgumentList.Add("Bypass");
        process.StartInfo.ArgumentList.Add("-Command");
        process.StartInfo.ArgumentList.Add(script);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(OperationTimeout);
        try
        {
            process.Start();
            var outputTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errorTask = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var output = await outputTask.ConfigureAwait(false);
            var error = await errorTask.ConfigureAwait(false);
            if (output.Length > MaxOutputChars)
            {
                throw new InvalidOperationException("Windows UI Automation output exceeded the bounded size.");
            }

            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? "Windows UI Automation helper failed." : error[..Math.Min(240, error.Length)]);
            }

            return output;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            throw new TimeoutException("Windows UI Automation inspection timed out.");
        }
        catch
        {
            TryKill(process);
            throw;
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (Win32Exception)
        {
        }
    }

    private static IntPtr ParseWindowHandle(string windowId)
    {
        if (long.TryParse(windowId, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var handle))
        {
            return new IntPtr(handle);
        }

        return IntPtr.Zero;
    }

    private sealed record UiaInspectionJson(bool Matched, bool Truncated, UiaElementJson[]? Elements);

    private sealed record UiaElementJson(string? Name, string? AutomationId, string? Role, bool Enabled, bool Offscreen, int X, int Y, int Width, int Height, string? Id, bool CanInvoke, string? Value);
}

public sealed class WindowsUiaWindowElementActionGateway : IWindowElementActionGateway
{
    private const string InvokeScriptTemplate = """
        $ErrorActionPreference = 'Stop'
        [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
        Add-Type -Namespace ArtasUiaDpi -Name NativeMethods -MemberDefinition '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetProcessDPIAware();'
        [void][ArtasUiaDpi.NativeMethods]::SetProcessDPIAware()
        $handle = HANDLE_VALUE
        $runtime = 'RUNTIME_VALUE'
        $script:found = $null
        Add-Type -AssemblyName UIAutomationClient
        Add-Type -AssemblyName UIAutomationTypes
        function Get-UiaFallbackRuntimeId([string]$name, [string]$automationId, [int]$x, [int]$y) {
            $identity = $name + '|' + $automationId + '|' + $x.ToString([System.Globalization.CultureInfo]::InvariantCulture) + ',' + $y.ToString([System.Globalization.CultureInfo]::InvariantCulture)
            [int64]$hash = 17
            foreach ($character in $identity.ToCharArray()) { $hash = (($hash * 31) + [int][char]$character) % 1999999999 }
            return '9' + $hash.ToString([System.Globalization.CultureInfo]::InvariantCulture)
        }
        function Find-UiaElement($element, [int]$depth) {
            if ($null -ne $script:found -or $depth -gt 18) { return }
            try { $current = $element.Current } catch { return }
            $runtimeId = ''
            try { $runtimeId = (($element.GetRuntimeId() | ForEach-Object { $_.ToString([System.Globalization.CultureInfo]::InvariantCulture) }) -join '-') } catch {}
            if ($runtimeId.Length -eq 0) {
                $rect = $current.BoundingRectangle
                $runtimeId = Get-UiaFallbackRuntimeId ([string]$current.Name) ([string]$current.AutomationId) ([int]$rect.X) ([int]$rect.Y)
            }
            if ($runtimeId -eq $runtime) { $script:found = $element; return }
            try { $child = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetFirstChild($element) } catch { return }
            $guard = 0
            while ($null -ne $child -and $guard -lt 100 -and $null -eq $script:found) {
                Find-UiaElement $child ($depth + 1)
                try { $child = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetNextSibling($child) } catch { $child = $null }
                $guard++
            }
        }
        $root = [System.Windows.Automation.AutomationElement]::RootElement
        $windowCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Window)
        $windows = $root.FindAll([System.Windows.Automation.TreeScope]::Children, $windowCondition)
        $target = $null
        foreach ($candidate in $windows) {
            if ([int64]$candidate.Current.NativeWindowHandle -eq $handle) { $target = $candidate; break }
        }
        if ($null -ne $target) { Find-UiaElement $target 1 }
        if ($null -eq $script:found) { 'missing'; exit 0 }
        $pattern = $null
        try { $pattern = $script:found.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern) } catch {}
        if ($null -eq $pattern) { 'nopattern'; exit 0 }
        $pattern.Invoke()
        'invoked'
        """;

    public Task<AccessibilityActionResolution> ResolveDefaultActionAsync(AccessibilityObjectReference reference, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows() || !WindowsUiaWindowElementInspector.TryDecodeReference(reference, out _, out _))
        {
            return Task.FromResult(new AccessibilityActionResolution(AccessibilityActionResolutionStatus.NotSupported));
        }

        return Task.FromResult(reference.Path.EndsWith("|invoke", StringComparison.Ordinal)
            ? new AccessibilityActionResolution(AccessibilityActionResolutionStatus.Ready, new AccessibilityActionInfo(0, "invoke", "Windows UI Automation InvokePattern"))
            : new AccessibilityActionResolution(AccessibilityActionResolutionStatus.NoUnambiguousDefault));
    }

    public async Task<AccessibilityActionInvocationStatus> InvokeActionAsync(AccessibilityObjectReference reference, AccessibilityActionInfo action, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows() || !string.Equals(action.Name, "invoke", StringComparison.OrdinalIgnoreCase) || !File.Exists(WindowsUiaWindowElementInspector.PowerShellPath) || !WindowsUiaWindowElementInspector.TryDecodeReference(reference, out var handle, out var runtimeId))
        {
            return AccessibilityActionInvocationStatus.Unavailable;
        }

        var script = InvokeScriptTemplate
            .Replace("HANDLE_VALUE", handle.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("RUNTIME_VALUE", runtimeId, StringComparison.Ordinal);
        try
        {
            var output = await WindowsUiaWindowElementInspector.RunPowerShellAsync(script, cancellationToken).ConfigureAwait(false);
            return output.Trim() switch
            {
                "invoked" => AccessibilityActionInvocationStatus.Invoked,
                "missing" or "nopattern" => AccessibilityActionInvocationStatus.Rejected,
                _ => AccessibilityActionInvocationStatus.Unavailable,
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or Win32Exception or IOException)
        {
            return AccessibilityActionInvocationStatus.Unavailable;
        }
    }
}
