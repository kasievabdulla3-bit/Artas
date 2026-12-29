using System.Text.Json;
using Artas.Core.Paths;

namespace Artas.Engine;

// The old index mixed project history with approvals. Never infer permission from that history.
internal sealed class DesktopDirectories
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private readonly Dictionary<string,string> standard = new(Paths);
    private readonly HashSet<string> allowed = new(Paths);
    private readonly HashSet<string> pending = new(Paths);
    private readonly string? store;

    internal sealed record Entry(string Name, string Path, bool Enabled, bool Standard, bool Review);
    private sealed record Catalog(string[] Allowed, string[] Pending);

    public DesktopDirectories(string? chatDirectory)
    {
        if (string.IsNullOrEmpty(chatDirectory)) return;
        var folder = Path.GetDirectoryName(chatDirectory)!;
        store = Path.Combine(folder,"operator-directories.json");
        foreach (var (key, title) in new[] { ("desktop","Рабочий стол"), ("documents","Документы"),
            ("downloads","Загрузки"), ("pictures","Изображения"), ("music","Музыка"), ("videos","Видео") })
            if (KnownUserFolders.TryResolveKnownFolder(key, out var path) && path is not null && Directory.Exists(path))
                standard[Path.GetFullPath(path)] = title;
        try
        {
            if (File.Exists(store))
            {
                var state = Load<Catalog>(store) ?? throw new JsonException();
                if (state.Allowed is null || state.Pending is null) throw new JsonException();
                allowed.UnionWith(state.Allowed.Where(Valid));
                pending.UnionWith(state.Pending.Where(Valid));
            }
            else
            {
                allowed.UnionWith(standard.Keys);
                var old = Path.Combine(folder,"desktop-directories.json");
                if (File.Exists(old)) pending.UnionWith((Load<string[]>(old) ?? []).Where(Valid));
            }
            pending.ExceptWith(allowed);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            allowed.Clear();
            pending.Clear();
            LoadError = true;
        }
    }

    public bool LoadError { get; }
    private static T? Load<T>(string file)
    {
        if (new FileInfo(file).Length > 262144) throw new IOException("Список папок слишком большой.");
        return JsonSerializer.Deserialize<T>(File.ReadAllText(file));
    }
    private static bool Valid(string? path) => path is not null && Path.IsPathFullyQualified(path)
        && path[0] != Path.DirectorySeparatorChar && Directory.Exists(path);
    public Entry[] List() => standard.Keys.Concat(allowed).Concat(pending).Distinct(Paths)
        .Select(p => new Entry(standard.GetValueOrDefault(p,Path.GetFileName(p)),p,allowed.Contains(p),
            standard.ContainsKey(p),pending.Contains(p))).ToArray();

    public string[] Snapshot() => allowed.Where(Valid).Where(path =>
    {
        try { return TrustedRoot.PathsEqual(path, UserFilePathResolver.ValidateSafeLocation(path,true)); }
        catch (Exception e) when (e is Artas.Core.Errors.ArtasException or IOException or UnauthorizedAccessException) { return false; }
    }).ToArray();

    public string Resolve(string path) => List().FirstOrDefault(e => Paths.Equals(e.Path,path))?.Path
        ?? throw new InvalidOperationException("Папка отсутствует в списке.");

    public void Set(string input, bool enable)
    {
        if (store is null || LoadError) throw new InvalidOperationException("Не удалось прочитать список. Проверьте operator-directories.json.");
        var path = enable ? TrustedRoot.Create(UserFilePathResolver.ValidateSafeLocation(input,true)).FullPath : Resolve(input);
        if (enable && !Valid(path)) throw new InvalidOperationException("Выберите локальную папку.");
        var next = new HashSet<string>(allowed,Paths);
        if (enable) next.Add(path); else next.Remove(path);
        var review = pending.Where(p => !Paths.Equals(input,p)).ToArray();
        Directory.CreateDirectory(Path.GetDirectoryName(store)!);
        var data = JsonSerializer.SerializeToUtf8Bytes(new Catalog([..next],review));
        if (data.Length > 262144) throw new InvalidOperationException("Список папок слишком большой.");
        File.WriteAllBytes(store+".tmp",data);
        File.Move(store+".tmp",store,true);
        allowed.Clear();
        allowed.UnionWith(next);
        pending.Remove(input);
    }
}
