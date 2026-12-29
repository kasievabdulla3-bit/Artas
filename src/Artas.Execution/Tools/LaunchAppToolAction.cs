using System.Collections.Concurrent;
using Artas.Core.Privacy;
using Artas.Core.Security;
using Artas.Core.Tools;
using Artas.Execution.Applications;

namespace Artas.Execution.Tools;

public sealed class LaunchAppToolAction(IDesktopLauncher launcher, ApplicationCatalog? catalog = null) : TrustedFileToolAction
{
    private readonly ConcurrentDictionary<string, byte> _missesRefreshed = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> DangerousLaunchNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "bash", "sh", "dash", "zsh", "fish", "cmd", "powershell", "pwsh", "wscript", "cscript", "mshta", "rundll32", "regsvr32", "msiexec",
        "shutdown", "taskkill", "net", "netsh", "sc", "reg", "regedit", "wmic", "wsl", "python", "python3", "pythonw", "ssh", "telnet", "ftp", "curl", "wget",
        "terminal", "konsole", "xterm", "gnome-terminal", "alacritty", "kitty", "wezterm",
    };

    public override ToolDefinition Definition { get; } = new("launch_app", "Launch an installed application from the local app index or PATH without invoking a shell; indirect/argument-carrying or shell-like targets require exact confirmation.", ToolRiskLevel.LocalMutation, false, false, false);

    public override async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var resolution = await ResolveLaunchAfterOneRefreshAsync(request, cancellationToken).ConfigureAwait(false);
        string? error = null;
        string? exactTarget = null;
        if (resolution is null)
        {
            _ = ResolveLaunch(request, out error, out exactTarget);
        }
        else
        {
            exactTarget = resolution.ExecutablePath;
        }

        if (resolution is null)
        {
            return ToolValidationResult.Blocked(error!, exactTarget);
        }

        var dangerous = request.Origin == ToolExecutionOrigin.DirectUser ? null : DangerousReason(resolution.ExecutablePath);
        var hasArguments = resolution.Arguments.Count != 0 && !resolution.TrustedArguments;
        var directPathNeedsApproval = string.Equals(resolution.Source, "path", StringComparison.Ordinal) && request.Origin != ToolExecutionOrigin.DirectUser;
        if (dangerous is null && !hasArguments && !directPathNeedsApproval && (!resolution.UntrustedDefinition || request.Origin == ToolExecutionOrigin.DirectUser))
        {
            return ToolValidationResult.Allowed(resolution.ExecutablePath);
        }

        var reason = dangerous ?? (hasArguments
            ? "application definition carries command-line arguments that can change its behavior"
            : directPathNeedsApproval
                ? "autonomous plan wants to execute an exact local file path"
                : "application comes from a user-writable or custom index entry rather than a trusted system definition");
        var fingerprint = OperationFingerprint(resolution.DefinitionState, resolution.ExecutablePath, string.Join('\u001f', resolution.Arguments), resolution.WorkingDirectory ?? string.Empty);
        var argumentText = resolution.Arguments.Count == 0
            ? "none"
            : ExternalTextSanitizer.SanitizeSingleLine(PrivacyGateway.Redact(string.Join(' ', resolution.Arguments)).Text, 800);
        var explanation = $"{reason}; exact executable: {resolution.ExecutablePath}; arguments: {argumentText}; source: {resolution.Source}";
        return ToolValidationResult.RequiresConfirmation(explanation, resolution.ExecutablePath, fingerprint);
    }

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var resolution = await ResolveLaunchAfterOneRefreshAsync(request, cancellationToken).ConfigureAwait(false);
        if (resolution is null)
        {
            _ = ResolveLaunch(request, out var error, out _);
            return ToolExecutionResult.Blocked(error ?? "Приложение не найдено.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (launcher is DesktopLauncher)
        {
            DesktopLauncher.LaunchApplication(resolution.ExecutablePath, resolution.Arguments, resolution.WorkingDirectory, verifyImmediateExit: !resolution.UsesIndirectLauncher);
        }
        else
        {
            launcher.LaunchApplication(resolution.ExecutablePath, resolution.Arguments, resolution.WorkingDirectory);
        }
        return ToolExecutionResult.Success(
            $"Приложение запущено: {resolution.DisplayName}",
            $"executable: {resolution.ExecutablePath}; arguments: {resolution.Arguments.Count}; source: {resolution.Source}");
    }

    private async Task<ApplicationLaunchPlan?> ResolveLaunchAfterOneRefreshAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var resolution = ResolveLaunch(request, out _, out _);
        if (resolution is not null || catalog is null)
        {
            return resolution;
        }

        var name = RequiredString(request, "name").Trim();
        if (!IsAcceptableQueryName(name) || !_missesRefreshed.TryAdd(ApplicationCatalog.Normalize(name), 0))
        {
            return null;
        }

        _ = await catalog.RescanAsync(launcher, cancellationToken).ConfigureAwait(false);
        return ResolveLaunch(request, out _, out _);
    }

    private ApplicationLaunchPlan? ResolveLaunch(ToolExecutionRequest request, out string? error, out string? exactTarget)
    {
        error = null;
        exactTarget = null;
        var name = RequiredString(request, "name").Trim();
        if (Path.IsPathFullyQualified(name))
        {
            return ResolveDirectPath(name, out error, out exactTarget);
        }

        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            string resolvedExecutable;
            try
            {
                resolvedExecutable = ResolveUserPath(request, name, mustExist: true, allowAnySafeAbsolute: request.Origin == ToolExecutionOrigin.DirectUser);
            }
            catch (Exception ex) when (ex is Artas.Core.Errors.ArtasException or ArgumentException or IOException or UnauthorizedAccessException)
            {
                error = "Executable file was not found in the user/project scope: " + ExternalTextSanitizer.SanitizeSingleLine(name, 160);
                exactTarget = name;
                return null;
            }

            return ResolveDirectPath(resolvedExecutable, out error, out exactTarget);
        }

        if (!IsAcceptableQueryName(name))
        {
            error = "Application name must be bounded text without path separators or control characters; direct paths must be absolute executable paths.";
            exactTarget = null;
            return null;
        }

        var resolution = catalog?.Resolve(name, launcher) ?? (launcher.ResolveApplication(name) is { } direct ? ApplicationResolution.Direct(direct) : ApplicationResolution.Missing());
        if (resolution.Candidates.Count != 0)
        {
            error = "Нашёл несколько похожих приложений: " + string.Join(", ", resolution.Candidates) + ". Уточни какое запустить.";
            return null;
        }

        if (resolution.Entry is not null)
        {
            if (!ApplicationCatalog.TryCreateLaunchPlan(resolution.Entry, out var plan, out error))
            {
                exactTarget = resolution.Entry.Target;
                return null;
            }

            exactTarget = plan.ExecutablePath;
            return plan;
        }

        if (resolution.DirectExecutable is null)
        {
            error = $"Не нашёл «{name}» в индексе приложений и PATH. Проверьте точное название; если программа установлена вне стандартных папок, добавьте её папку в game_dirs.";
            exactTarget = null;
            return null;
        }

        ApplicationCatalog.TryCreateDirectLaunchPlan(resolution.DirectExecutable, out var directPlan);
        exactTarget = directPlan.ExecutablePath;
        return directPlan;
    }

    private static ApplicationLaunchPlan? ResolveDirectPath(string input, out string? error, out string? exactTarget)
    {
        error = null;
        exactTarget = input;
        if (input.Length > 500 || input.Any(char.IsControl))
        {
            error = "Executable path is too long or contains control characters.";
            return null;
        }

        string fullPath;
        try
        {
            fullPath = Artas.Core.Paths.PathLinkResolver.ResolveExistingLinks(Path.GetFullPath(input)) ?? string.Empty;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            error = "Executable path could not be safely resolved.";
            return null;
        }

        if (fullPath.Length == 0 || !File.Exists(fullPath) || (File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
        {
            error = "Executable file does not exist or crosses an unsafe link.";
            return null;
        }

        var extension = Path.GetExtension(fullPath);
        if (!extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".com", StringComparison.OrdinalIgnoreCase) && !(OperatingSystem.IsWindows() && extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase)))
        {
            error = "Direct application launch accepts only .exe/.com files and Windows shortcuts.";
            return null;
        }

        ApplicationCatalog.TryCreateDirectLaunchPlan(fullPath, out var plan);
        exactTarget = plan.ExecutablePath;
        return plan;
    }

    private static string? DangerousReason(string executablePath)
    {
        var basename = Path.GetFileNameWithoutExtension(executablePath);
        return basename.Length != 0 && DangerousLaunchNames.Contains(basename)
            ? "shell/interpreter/terminal/system utility can become an indirect command execution chain"
            : null;
    }

    private static bool IsAcceptableQueryName(string name) =>
        name.Length is >= 1 and <= 240
        && !name.Any(char.IsControl)
        && !name.Contains('/')
        && !name.Contains('\\');
}
