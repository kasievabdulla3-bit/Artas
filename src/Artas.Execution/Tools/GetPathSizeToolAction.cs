using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class GetPathSizeToolAction : TrustedFileToolAction
{
    private const int MaxEntries = 10000;

    public override ToolDefinition Definition { get; } = new("get_path_size", "Measure the size of one safe user file or folder with a bounded scan.", ToolRiskLevel.ReadOnly, true, false, false);

    public override Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var path = ResolveUserPath(request, RequiredString(request, "path"), mustExist: true, allowAnySafeAbsolute: request.Origin == ToolExecutionOrigin.DirectUser);
        return Validation(ToolValidationResult.Allowed(path));
    }

    public override Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var path = ResolveUserPath(request, RequiredString(request, "path"), mustExist: true, allowAnySafeAbsolute: request.Origin == ToolExecutionOrigin.DirectUser);
        try
        {
            if (File.Exists(path))
            {
                var fileLength = new FileInfo(path).Length;
                return Task.FromResult(ToolExecutionResult.Success($"Файл {Path.GetFileName(path)} занимает {FormatBytes(fileLength)}.", path));
            }

            if (!Directory.Exists(path))
            {
                return Task.FromResult(ToolExecutionResult.Failed("Файл или папка не существует.", path));
            }

            long bytes = 0;
            var entries = 0;
            var truncated = false;
            var inaccessible = 0;
            var stack = new Stack<string>();
            stack.Push(path);
            while (stack.Count != 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var current = stack.Pop();
                IEnumerable<string> children;
                try
                {
                    children = Directory.EnumerateFileSystemEntries(current).ToArray();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    inaccessible++;
                    continue;
                }

                foreach (var child in children)
                {
                    if (++entries > MaxEntries)
                    {
                        truncated = true;
                        break;
                    }

                    FileSystemInfo info = File.Exists(child) ? new FileInfo(child) : new DirectoryInfo(child);
                    if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        continue;
                    }

                    if (info is FileInfo file)
                    {
                        bytes += file.Length;
                    }
                    else if (info is DirectoryInfo)
                    {
                        stack.Push(child);
                    }
                }

                if (truncated)
                {
                    break;
                }
            }

            var suffix = truncated
                ? " Подсчёт остановлен на " + MaxEntries + " элементах, поэтому размер минимальный и неполный."
                : inaccessible == 0 ? string.Empty : " Недоступных элементов пропущено: " + inaccessible + ".";
            return Task.FromResult(ToolExecutionResult.Success($"Папка {Path.GetFileName(path)} занимает минимум {FormatBytes(bytes)} ({entries} проверенных элементов).{suffix}", path));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult(ToolExecutionResult.Cancelled());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(ToolExecutionResult.Failed("Не удалось измерить размер.", ex.Message));
        }
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["байт", "КБ", "МБ", "ГБ", "ТБ"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? bytes + " байт" : value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " " + units[unit];
    }
}
