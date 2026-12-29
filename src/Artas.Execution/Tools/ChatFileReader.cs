using Artas.Core.Paths;
using Artas.Core.Security;
using Artas.Execution.Search;

namespace Artas.Execution.Tools;

public static class ChatFileReader
{
    public static string Validate(string file)
    {
        if (!Path.IsPathFullyQualified(file) || ArtasReservedPathNames.ContainsReservedComponent(file))
            throw new InvalidOperationException("Выберите обычный файл.");
        var safe = UserFilePathResolver.ValidateSafeLocation(file, true);
        if (!TrustedRoot.PathsEqual(file, safe) || !File.Exists(safe) || new FileInfo(safe).Length > 16 * 1024 * 1024)
            throw new InvalidOperationException("Выберите файл до 16 МБ без символических ссылок.");
        return safe;
    }

    public static string Read(IEnumerable<string> paths, CancellationToken token)
    {
        var items = paths.Take(8).ToArray();
        var limit = 30000 / Math.Max(1, items.Length);
        var parts = new List<string>();
        foreach (var input in items)
        {
            token.ThrowIfCancellationRequested();
            var path = Validate(input);
            var ext = Path.GetExtension(path).ToLowerInvariant();
            string text;
            if (OfficeDocumentEditor.IsOfficeDocument(ext))
                text = OfficeDocumentEditor.ReadText(path, ext, limit, token);
            else if (ext == ".pdf") text = PdfTextExtractor.Extract(path, limit, token).Text;
            else if (ext == ".rtf") text = RtfTextExtractor.Extract(path, token);
            else if (ext is ".jpg" or ".jpeg" or ".png")
            {
                var image = Image(path);
                text = $"Изображение {image.Width} × {image.Height} для вставки в презентацию. Визуальный анализ не выполнялся.";
            }
            else
            {
                using var reader = new StreamReader(path, new System.Text.UTF8Encoding(false, true));
                var buffer = new char[limit + 1];
                text = new string(buffer, 0, reader.ReadBlock(buffer,0,buffer.Length));
                if (text.Contains('\0')) throw new InvalidOperationException("Этот формат вложения не поддерживается.");
            }
            if (text.Length >= limit) text = text[..limit] + " … [фрагмент]";
            parts.Add(Path.GetFileName(path) + "\n" + SecretTextRedactor.Redact(text));
        }
        return string.Join("\n\n",parts);
    }

    internal static PresentationImageData Image(string path)
    {
        var bytes = File.ReadAllBytes(Validate(path));
        var ext = Path.GetExtension(path).Equals(".png",StringComparison.OrdinalIgnoreCase) ? ".png" : ".jpg";
        if (!PresentationImageCollector.TryGetImageDimensions(bytes, ext, out var width, out var height)
            || (long)width * height > 40000000)
            throw new InvalidOperationException("Изображение повреждено или превышает 40 мегапикселей.");
        return new PresentationImageData(bytes,ext,Path.GetFileName(path),width,height);
    }
}
