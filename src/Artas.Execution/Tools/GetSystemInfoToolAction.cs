using Artas.Core.SystemStatus;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class GetSystemInfoToolAction(ISystemStatusProvider provider) : IToolAction
{
    public ToolDefinition Definition { get; } = new("get_system_info", "Get local hardware and operating system information.", ToolRiskLevel.ReadOnly, false, false, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(ToolValidationResult.Allowed());

    public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var info = provider.GetSystemInfo();
        var memory = info.TotalMemoryBytes is { } bytes ? FormatBytes(bytes) : "unknown";
        var detail = $"ОС: {info.OsDescription}\nАрхитектура: {info.Architecture}\nКомпьютер: {info.MachineName}\nЛогических процессоров: {info.ProcessorCount}\nПамять: {memory}";
        try
        {
            var requestedDrive = request.Intent.Arguments.TryGetValue("drive", out var rawDrive) ? rawDrive?.ToString()?.Trim().TrimEnd(':', '\\', '/') : null;
            var systemRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? Path.GetPathRoot(Environment.CurrentDirectory);
            var driveRoot = requestedDrive is { Length: 1 } letter && char.IsAsciiLetter(letter[0]) && OperatingSystem.IsWindows()
                ? char.ToUpperInvariant(letter[0]) + ":\\"
                : systemRoot;
            if (!string.IsNullOrWhiteSpace(driveRoot))
            {
                var drive = new DriveInfo(driveRoot);
                detail += $"\nДиск {drive.Name}: свободно {FormatBytes(drive.AvailableFreeSpace)} из {FormatBytes(drive.TotalSize)}";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        return Task.FromResult(ToolExecutionResult.Success("Информация о системе получена.", detail));
    }

    private static string FormatBytes(long bytes) => bytes >= 1024L * 1024 * 1024 ? $"{bytes / 1024.0 / 1024 / 1024:0.0} GB" : $"{bytes / 1024.0 / 1024:0.0} MB";
}
