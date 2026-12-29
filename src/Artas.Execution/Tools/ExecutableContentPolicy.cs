namespace Artas.Execution.Tools;

internal static class ExecutableContentPolicy
{
    private static readonly HashSet<string> Suffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".bat", ".cmd", ".ps1", ".psm1", ".msi", ".com", ".scr", ".vbs", ".vbe",
        ".sh", ".py", ".pyw", ".js", ".pl", ".rb", ".php", ".lua", ".jar", ".lnk", ".url",
        ".hta", ".jse", ".wsf", ".wsh", ".reg", ".msc", ".cpl", ".rdp",
    };

    public static bool HasExecutableSuffix(string path) => Suffixes.Contains(Path.GetExtension(path));

    public static bool HasExecutableMagic(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return HasExecutableMagic(stream);
    }

    public static bool HasExecutableMagic(Stream stream)
    {
        Span<byte> head = stackalloc byte[4];
        var read = stream.Read(head);
        return (read >= 2 && head[0] == (byte)'M' && head[1] == (byte)'Z')
            || (read >= 4 && head[0] == 0x7f && head[1] == (byte)'E' && head[2] == (byte)'L' && head[3] == (byte)'F')
            || (read >= 2 && head[0] == (byte)'#' && head[1] == (byte)'!');
    }
}
