using System.Text;

namespace Artas.Infrastructure.Files;

internal static class BoundedJsonLinesReader
{
    public static string[] ReadTailLines(string path, long maxBytes, out bool readError, out bool truncated)
    {
        readError = false;
        truncated = false;
        try
        {
            if (!File.Exists(path))
            {
                return [];
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (stream.Length == 0)
            {
                return [];
            }

            truncated = stream.Length > maxBytes;
            var bytesToRead = (int)Math.Min(stream.Length, maxBytes);
            if (truncated)
            {
                stream.Seek(-bytesToRead, SeekOrigin.End);
            }

            var bytes = new byte[bytesToRead];
            stream.ReadExactly(bytes);
            var text = Encoding.UTF8.GetString(bytes);
            if (truncated)
            {
                var firstLineEnd = text.IndexOf('\n');
                if (firstLineEnd < 0 || firstLineEnd == text.Length - 1)
                {
                    return [];
                }

                text = text[(firstLineEnd + 1)..];
            }

            var lines = text.Split('\n');
            return lines.Length != 0 && lines[^1].Length == 0 ? lines[..^1] : lines;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            readError = true;
            return [];
        }
    }
}
