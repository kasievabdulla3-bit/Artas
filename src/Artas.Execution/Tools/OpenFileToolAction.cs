using System.ComponentModel;
using Artas.Core.Paths;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class OpenFileToolAction(IDesktopLauncher launcher) : TrustedFileToolAction
{
    private static readonly HashSet<string> ExecutableSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".bat", ".cmd", ".ps1", ".psm1", ".msi", ".com", ".scr", ".vbs", ".vbe",
        ".sh", ".py", ".pyw", ".js", ".pl", ".rb", ".php", ".lua", ".jar",
        ".lnk", ".url", ".hta", ".jse", ".wsf", ".wsh", ".reg", ".msc", ".cpl", ".rdp",
    };

    private static readonly HashSet<string> ActiveContentSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".html", ".htm", ".xhtml", ".mhtml", ".mht", ".svg", ".xml",
        ".docm", ".xlsm", ".pptm", ".xlam", ".doc", ".xls", ".ppt",
        ".dotm", ".xltm", ".potm", ".ppsm",
        ".pdf", ".rtf", ".chm", ".xps", ".oxps",
    };

    public override ToolDefinition Definition { get; } = new("open_file", "Open an ordinary user/project file in the system-associated application; autonomous active content requires exact confirmation.", ToolRiskLevel.ExternalEffect, false, false, false);

    public override Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!launcher.CanOpenPaths)
        {
            return Validation(ToolValidationResult.Blocked("No supported system file opener is available on this desktop."));
        }

        var fullPath = ResolveExistingFile(request);
        if (!File.Exists(fullPath))
        {
            return Validation(ToolValidationResult.Blocked("Файл не существует.", fullPath));
        }

        if (IsUnsafeExecutable(fullPath, out var executableReason))
        {
            return Validation(ToolValidationResult.Blocked(executableReason!, fullPath));
        }

        if (!ActiveContentSuffixes.Contains(Path.GetExtension(fullPath)) || request.Origin == ToolExecutionOrigin.DirectUser)
        {
            return Validation(ToolValidationResult.Allowed(fullPath));
        }

        return Validation(ToolValidationResult.RequiresConfirmation(
            "This file type may execute scripts, macros or embedded active content in the associated application.",
            fullPath,
            OperationFingerprint(ExistingFileFingerprint(fullPath), fullPath)));
    }

    public override Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var fullPath = ResolveExistingFile(request);
        if (!File.Exists(fullPath))
        {
            return Result(ToolExecutionResult.Blocked("Файл не существует.", fullPath));
        }

        if (IsUnsafeExecutable(fullPath, out var executableReason))
        {
            return Result(ToolExecutionResult.Blocked(executableReason!, fullPath));
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            launcher.OpenPath(fullPath);
            return Result(ToolExecutionResult.Success($"Открыл файл: {fullPath}"));
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or IOException or UnauthorizedAccessException)
        {
            return Result(ToolExecutionResult.Failed("Системное открытие файла не сработало.", ex.Message));
        }
    }

    private static string ResolveExistingFile(ToolExecutionRequest request)
    {
        var input = RequiredString(request, "path");
        if (request.TrustedRoot?.ChatFiles is { Count: > 0 } attached && Path.GetFileName(input) == input)
        {
            var matches = attached.Where(p => Path.GetFileName(p).Equals(input, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length > 1) throw new InvalidOperationException("У нескольких вложений совпадает имя. Укажите полный путь.");
            if (matches.Length == 1) return ChatFileReader.Validate(matches[0]);
        }
        var fullPath = ResolveOpenPath(request, input);
        if (!File.Exists(fullPath) && Path.GetExtension(fullPath).Length == 0)
        {
            var textCandidate = ResolveOpenPath(request, input.TrimEnd() + ".txt");
            if (File.Exists(textCandidate))
            {
                return textCandidate;
            }
        }

        return fullPath;
    }

    private static bool IsUnsafeExecutable(string fullPath, out string? reason)
    {
        reason = null;
        if (ExecutableSuffixes.Contains(Path.GetExtension(fullPath)))
        {
            reason = "Executable files, scripts, shortcuts and shell association artifacts are not opened by autonomous file tools.";
            return true;
        }

        try
        {

            Span<byte> header = stackalloc byte[4];
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var read = stream.Read(header);
            if (read >= 4 && header[0] == 0x7f && header[1] == (byte)'E' && header[2] == (byte)'L' && header[3] == (byte)'F')
            {
                reason = "File is an ELF executable and will not be opened by autonomous file tools.";
                return true;
            }

            if (read >= 2 && header[0] == (byte)'#' && header[1] == (byte)'!')
            {
                reason = "File starts with a script shebang and will not be opened by autonomous file tools.";
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            reason = "File could not be safely classified before opening; access is denied fail-closed.";
            return true;
        }

        return false;
    }
}
