using Artas.Core.Paths;
using Artas.Core.Workspace;

namespace Artas.Engine;

// The Qt editor only holds relative names. Keep the revision proof on the native side.
internal sealed class DesktopProject(IWorkspaceService workspace)
{
    private readonly Dictionary<string, WorkspaceDocument> open = new(StringComparer.Ordinal);
    private readonly HashSet<string> entries = new(StringComparer.Ordinal);
    private TrustedRoot? root;

    public async Task<WorkspaceScanResult> ScanAsync(string path)
    {
        var next = TrustedRoot.Create(path);
        if (!TrustedRoot.PathsEqual(next.FullPath, path))
            throw new InvalidOperationException("Путь к папке изменился. Выберите её заново.");
        var scan = await Task.Run(() => workspace.Scan(next, CancellationToken.None)).ConfigureAwait(true);
        if (root != next) open.Clear();
        root = next;
        entries.Clear();
        foreach (var item in scan.Entries.Where(x => !x.IsDirectory)) entries.Add(item.RelativePath);
        return scan;
    }

    public async Task<object> ReadAsync(string path, string name, bool reload)
    {
        var current = Verify(path);
        if (!entries.Contains(name)) throw new InvalidOperationException("Обновите список файлов.");
        if (!open.TryGetValue(name, out var document) || reload)
        {
            if (open.Count >= 48 && !open.ContainsKey(name)) throw new InvalidOperationException("Закройте одну из вкладок.");
            document = await workspace.OpenAsync(current, name, CancellationToken.None).ConfigureAwait(true);
            open[name] = document;
        }
        return new { document.Text, document.Editable, document.EditReason };
    }

    public async Task SaveAsync(string path, string name, string text)
    {
        var current = Verify(path);
        if (!open.TryGetValue(name, out var doc) || !doc.Editable || text.Length > WorkspaceTextLimits.MaxEditableChars)
            throw new InvalidOperationException("Сохранение недоступно. Проверьте размер и права файла.");
        open[name] = await workspace.SaveAsync(current, name, text, doc.Length, doc.LastWriteTimeUtc,
            doc.ContentFingerprint, CancellationToken.None).ConfigureAwait(true);
    }

    public Task CreateAsync(string path, string name, bool directory) =>
        CreateAtAsync(Verify(path), name, directory);

    public async Task CreateAtAsync(TrustedRoot current, string name, bool directory)
    {
        if(name.Length==0||Path.IsPathRooted(name)||name.Split('/','\\').Any(part=>string.IsNullOrWhiteSpace(part)||part is "." or ".."||part.IndexOfAny(Path.GetInvalidFileNameChars())>=0))
            throw new InvalidOperationException("Проверьте имя.");
        if(directory)await workspace.CreateDirectoryAsync(current,name,CancellationToken.None);
        else await workspace.CreateAsync(current,name,"",CancellationToken.None);
    }

    public void Close(string name) => open.Remove(name);
    private TrustedRoot Verify(string path) =>
        root is not null && TrustedRoot.PathsEqual(root.FullPath, path) && root == TrustedRoot.Create(path)
            ? root : throw new InvalidOperationException("Папка проекта изменилась. Обновите дерево.");
}
