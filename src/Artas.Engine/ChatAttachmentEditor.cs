using Artas.Core.Files;
using Artas.Core.Paths;
using Artas.Execution.Tools;
using Artas.Infrastructure.Files;

namespace Artas.Engine;

internal sealed class ChatAttachmentEditor
{
    private const int Limit = 96 * 1024;
    private readonly SafeTextFileStore store = new();
    private sealed record Draft(string Id, string Chat, string Path, TextFileSnapshot Original);
    private Draft? draft;
    internal sealed record Preview(string Id, string Name, string Text);

    public static bool Supports(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".txt" or ".md" or ".csv" or ".json" or ".yaml" or ".yml" or ".toml" or ".log" or ".tsv";

    private static TrustedRoot Parent(string path) => TrustedRoot.Create(Path.GetDirectoryName(ChatFileReader.Validate(path))!);

    public async Task<Preview> ReadAsync(string chat, string path)
    {
        if (!Supports(path)) throw new InvalidOperationException("Правка доступна для текстовых вложений UTF-8 до 96 КБ.");
        var file = await store.ReadAsync(Parent(path), path, Limit, CancellationToken.None);
        if (file.Text.Contains('\0')) throw new InvalidOperationException("Нельзя редактировать двоичный файл.");
        draft = new Draft(Guid.NewGuid().ToString("N"), chat, path, file);
        return new Preview(draft.Id, Path.GetFileName(path), file.Text.TrimStart('\uFEFF'));
    }

    public void Clear() => draft = null;

    public async Task SaveAsync(string chat, string[] attachments, string id, string text)
    {
        if (draft is not { } current || current.Id != id || current.Chat != chat
            || !attachments.Contains(current.Path, StringComparer.OrdinalIgnoreCase) || text.Contains('\0'))
            throw new InvalidOperationException("Вложение изменилось. Откройте его заново.");
        var original = current.Original;
        var normalized = text.ReplaceLineEndings(original.Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n");
        if (original.Text.StartsWith('\uFEFF')) normalized = "\uFEFF" + normalized;
        draft = null;
        if (original.Text == normalized) return;
        await store.WriteAtomicallyAsync(Parent(current.Path), current.Path, normalized, Limit, original.Length,
            original.LastWriteTimeUtc, true, CancellationToken.None, original.ContentFingerprint);
    }
}
