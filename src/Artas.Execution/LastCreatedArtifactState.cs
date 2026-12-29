namespace Artas.Execution;

public sealed class LastCreatedArtifactState
{
    private sealed class History
    {
        public (string Path, bool IsFolder)? Latest, File, Folder, Presentation;
    }

    private readonly Dictionary<string, History> scopes = new(StringComparer.Ordinal);

    public void Remember(string path, bool isFolder, string scope = "")
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 4096 || path.Any(char.IsControl)) return;
        lock (scopes)
        {
            if (!scopes.TryGetValue(scope, out var history))
            {
                if (scopes.Count >= 128) scopes.Remove(scopes.Keys.First());
                scopes[scope] = history = new History();
            }
            history.Latest = (path, isFolder);
            if (isFolder) history.Folder = history.Latest;
            else
            {
                history.File = history.Latest;
                if (path.EndsWith(".pptx", StringComparison.OrdinalIgnoreCase)) history.Presentation = history.Latest;
            }
        }
    }

    public (string Path, bool IsFolder)? Current => Find("");

    public (string Path, bool IsFolder)? Find(string scope, string command = "")
    {
        lock (scopes)
        {
            if (!scopes.TryGetValue(scope, out var history)) return null;
            return command.Trim().Trim('.', '!').ToLowerInvariant() switch
            {
                "открой последнюю презентацию" => history.Presentation,
                "открой последний файл" or "открой последний документ" or "открой этот файл" => history.File,
                "открой эту папку" => history.Folder,
                _ => history.Latest
            };
        }
    }
}
