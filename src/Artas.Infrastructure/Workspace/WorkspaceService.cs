using System.Diagnostics;
using System.Text;
using Artas.Core.Errors;
using Artas.Core.Files;
using Artas.Core.Paths;
using Artas.Core.Workspace;
using Artas.Infrastructure.Files;

namespace Artas.Infrastructure.Workspace;

public sealed class WorkspaceService(ISafeTextFileStore textStore) : IWorkspaceService
{
    private const int MaxEntries = 1000;
    private const int MaxDepth = 8;
    private const int MaxEditableChars = WorkspaceTextLimits.MaxEditableChars;
    private const long MaxDocumentBytes = WorkspaceTextLimits.MaxDocumentBytes;
    private static readonly TimeSpan MaxScanTime = TimeSpan.FromMilliseconds(700);
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);
    private static readonly HashSet<string> EditableSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "", ".txt", ".md", ".markdown", ".json", ".csv", ".tsv", ".xml", ".yaml", ".yml",
        ".toml", ".ini", ".cfg", ".log", ".html", ".htm", ".css", ".js", ".py", ".svg",
        ".cs", ".ts", ".tsx", ".jsx", ".xaml", ".axaml", ".csproj", ".slnx", ".props", ".targets",
        ".java", ".c", ".h", ".cpp", ".hpp", ".rs", ".go", ".rb", ".php", ".swift", ".kt", ".kts",
        ".sh", ".ps1", ".bat", ".sql", ".vue", ".svelte", ".scss", ".less", ".editorconfig", ".gitignore",
    };

    public WorkspaceScanResult Scan(TrustedRoot root, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(root);
        var entries = new List<WorkspaceEntry>(256);
        var scanned = 0;
        var skipped = 0;
        var truncated = false;
        var readError = false;
        var stopwatch = Stopwatch.StartNew();
        var pending = new Stack<(string Path, int Depth)>();
        pending.Push((root.FullPath, 0));

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (scanned >= MaxEntries || stopwatch.Elapsed >= MaxScanTime)
            {
                truncated = true;
                break;
            }

            var (directory, depth) = pending.Pop();
            IEnumerator<string>? enumerator = null;
            try
            {
                enumerator = Directory.EnumerateFileSystemEntries(directory).GetEnumerator();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                skipped++;
                if (string.Equals(directory, root.FullPath, TrustedRoot.PathComparison))
                {
                    readError = true;
                }

                continue;
            }

            using (enumerator)
            {
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (scanned >= MaxEntries || stopwatch.Elapsed >= MaxScanTime)
                    {
                        truncated = true;
                        break;
                    }

                    string child;
                    try
                    {
                        if (!enumerator.MoveNext())
                        {
                            break;
                        }

                        child = enumerator.Current;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                    {
                        skipped++;
                        break;
                    }

                    scanned++;
                    var name = Path.GetFileName(child);
                    if (IsHiddenInternalName(name) || SensitivePathGuard.GetReason(child) is not null)
                    {
                        skipped++;
                        continue;
                    }

                    FileAttributes attributes;
                    long size = 0;
                    try
                    {
                        attributes = File.GetAttributes(child);
                        if ((attributes & FileAttributes.Directory) == 0)
                        {
                            size = new FileInfo(child).Length;
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                    {
                        skipped++;
                        continue;
                    }

                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        skipped++;
                        continue;
                    }

                    var isDirectory = (attributes & FileAttributes.Directory) != 0;
                    var relative = NormalizeRelativePath(root, child);
                    entries.Add(new WorkspaceEntry(relative, name, isDirectory, size));
                    if (isDirectory)
                    {
                        if (depth + 1 >= MaxDepth)
                        {
                            truncated = true;
                        }
                        else
                        {
                            pending.Push((child, depth + 1));
                        }
                    }
                }
            }
        }

        entries.Sort(static (left, right) => string.Compare(left.RelativePath, right.RelativePath, StringComparison.OrdinalIgnoreCase));
        return new WorkspaceScanResult(entries, scanned, skipped, truncated, readError);
    }

    public async Task<WorkspaceDocument> OpenAsync(TrustedRoot root, string relativePath, CancellationToken cancellationToken)
    {
        var normalized = NormalizeUserDocumentPath(root, relativePath, rejectHardLinks: false);
        var snapshot = await textStore.ReadAsync(root, normalized, MaxDocumentBytes, cancellationToken).ConfigureAwait(false);
        var fullPath = SafePathResolver.ResolveWithin(root, normalized, mustExist: true);
        var hardLinkAlias = !CanProveSingleFileName(fullPath);
        return CreateDocument(normalized, snapshot, hardLinkAlias);
    }

    public Task<WorkspaceDocument> SaveAsync(TrustedRoot root, string relativePath, string editedText, long expectedLength, DateTimeOffset expectedLastWriteTimeUtc, string expectedContentFingerprint, CancellationToken cancellationToken) =>
        SaveCoreAsync(root, relativePath, editedText, expectedLength, expectedLastWriteTimeUtc, expectedContentFingerprint, createBackup: true, cancellationToken);

    public Task<WorkspaceDocument> SaveWithoutAdditionalBackupAsync(TrustedRoot root, string relativePath, string editedText, long expectedLength, DateTimeOffset expectedLastWriteTimeUtc, string expectedContentFingerprint, CancellationToken cancellationToken) =>
        SaveCoreAsync(root, relativePath, editedText, expectedLength, expectedLastWriteTimeUtc, expectedContentFingerprint, createBackup: false, cancellationToken);

    private async Task<WorkspaceDocument> SaveCoreAsync(TrustedRoot root, string relativePath, string editedText, long expectedLength, DateTimeOffset expectedLastWriteTimeUtc, string expectedContentFingerprint, bool createBackup, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(editedText);
        var normalized = NormalizeUserDocumentPath(root, relativePath, rejectHardLinks: true);
        if (!IsEditableSuffix(Path.GetExtension(normalized)))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Этот формат нельзя безопасно редактировать как текст в мини-IDE.", normalized);
        }

        ValidateDocumentTextForWrite(normalized, editedText, "редактировать");

        var current = await textStore.ReadAsync(root, normalized, MaxDocumentBytes, cancellationToken).ConfigureAwait(false);
        var textToWrite = WorkspaceTextWriteNormalizer.PreserveUniformCrlf(current.Text, editedText);
        var saved = await textStore.WriteAtomicallyAsync(root, normalized, textToWrite, MaxDocumentBytes, expectedLength, expectedLastWriteTimeUtc, createBackup, cancellationToken, expectedContentFingerprint).ConfigureAwait(false);
        return CreateDocument(normalized, saved, hardLinkAlias: false);
    }

    public string ValidateCreatableDocumentPath(TrustedRoot root, string relativePath)
    {
        var plan = ValidateCreatableDocumentPlan(root, relativePath);
        if (plan.MissingParentDirectories.Count != 0)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Parent directory для нового файла должен уже существовать при обычном создании файла.", plan.RelativePath);
        }

        return plan.RelativePath;
    }

    public WorkspaceCreatableDocumentPlan ValidateCreatableDocumentPlan(TrustedRoot root, string relativePath)
    {
        ArgumentNullException.ThrowIfNull(root);
        var normalized = NormalizeUserDocumentPath(root, relativePath, rejectHardLinks: false, mustExist: false);
        if (!IsEditableSuffix(Path.GetExtension(normalized)))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Этот формат нельзя безопасно создать как текст в мини-IDE.", normalized);
        }

        var fullPath = SafePathResolver.ResolveWithin(root, normalized, mustExist: false);
        if (File.Exists(fullPath) || Directory.Exists(fullPath))
        {
            throw new ArtasException(ArtasErrorCode.FileConflict, "Файл уже существует и не будет перезаписан project-chat patch.", normalized);
        }

        var missing = new List<string>();
        var current = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(current))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Target file has no parent directory.", normalized);
        }

        while (!Directory.Exists(current))
        {
            if (File.Exists(current))
            {
                throw new ArtasException(ArtasErrorCode.FileConflict, "Parent path нового файла занят обычным файлом и не будет перезаписан.", normalized);
            }

            if (!SafePathResolver.IsInside(root, current) || TrustedRoot.PathsEqual(current, root.FullPath))
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Parent directory для нового файла не существует.", normalized);
            }

            missing.Insert(0, NormalizeRelativePath(root, current));
            current = Path.GetDirectoryName(current);
            if (string.IsNullOrWhiteSpace(current))
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Parent directory для нового файла не существует.", normalized);
            }
        }

        return new WorkspaceCreatableDocumentPlan(normalized, missing);
    }

    public Task<string> CreateDirectoryAsync(TrustedRoot root, string relativePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var normalized = NormalizeUserDocumentPath(root, relativePath, rejectHardLinks: false, mustExist: false);
        var fullPath = SafePathResolver.ResolveWithin(root, normalized, mustExist: false);
        if (File.Exists(fullPath) || Directory.Exists(fullPath))
        {
            throw new ArtasException(ArtasErrorCode.FileConflict, "Directory появилась во время применения patch и не будет использована как созданная Artas.", normalized);
        }

        var parent = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Parent directory для новой directory должна уже существовать в порядке создания patch.", normalized);
        }

        Directory.CreateDirectory(fullPath);
        return Task.FromResult(normalized);
    }

    public Task DeleteDirectoryIfEmptyAsync(TrustedRoot root, string relativePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var normalized = NormalizeUserDirectoryPath(root, relativePath, mustExist: true);
        var fullPath = SafePathResolver.ResolveWithin(root, normalized, mustExist: true);
        if (!Directory.Exists(fullPath) || File.Exists(fullPath))
        {
            throw new ArtasException(ArtasErrorCode.FileConflict, "Созданная patch directory отсутствует или заменена файлом; rollback её не трогает.", normalized);
        }

        if (Directory.EnumerateFileSystemEntries(fullPath).Any())
        {
            throw new ArtasException(ArtasErrorCode.FileConflict, "Созданная patch directory не пуста; rollback не удаляет внешнее содержимое.", normalized);
        }

        Directory.Delete(fullPath, recursive: false);
        return Task.CompletedTask;
    }

    public async Task<WorkspaceDocument> CreateAsync(TrustedRoot root, string relativePath, string text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        var normalized = ValidateCreatableDocumentPath(root, relativePath);
        ValidateDocumentTextForWrite(normalized, text, "создать");
        var snapshot = await textStore.CreateAtomicallyAsync(root, normalized, text, MaxDocumentBytes, cancellationToken).ConfigureAwait(false);
        return CreateDocument(normalized, snapshot, hardLinkAlias: false);
    }

    public async Task DeleteIfUnchangedAsync(TrustedRoot root, string relativePath, long expectedLength, DateTimeOffset expectedLastWriteTimeUtc, string expectedContentFingerprint, CancellationToken cancellationToken)
    {
        var normalized = NormalizeUserDocumentPath(root, relativePath, rejectHardLinks: true);
        var snapshot = await textStore.ReadAsync(root, normalized, MaxDocumentBytes, cancellationToken).ConfigureAwait(false);
        if (snapshot.Length != expectedLength
            || snapshot.LastWriteTimeUtc != expectedLastWriteTimeUtc
            || !string.Equals(snapshot.ContentFingerprint, expectedContentFingerprint, StringComparison.Ordinal))
        {
            throw new ArtasException(ArtasErrorCode.FileConflict, "Новый файл изменился после записи patch и не удалён automatic rollback.", normalized);
        }

        File.Delete(SafePathResolver.ResolveWithin(root, normalized, mustExist: true));
    }

    private static void ValidateDocumentTextForWrite(string normalized, string text, string verb)
    {
        if (text.Length > MaxEditableChars || Utf8.GetByteCount(text) > MaxDocumentBytes)
        {
            throw new ArtasException(ArtasErrorCode.FileTooLarge, "Мини-IDE может " + verb + " только небольшие текстовые файлы до 60000 символов.", normalized);
        }

        if (text.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "NUL-символы нельзя сохранять через текстовый редактор.", normalized);
        }
    }

    private static WorkspaceDocument CreateDocument(string relativePath, TextFileSnapshot snapshot, bool hardLinkAlias)
    {
        var editable = true;
        var reason = string.Empty;
        if (!IsEditableSuffix(Path.GetExtension(relativePath)))
        {
            editable = false;
            reason = "формат нельзя безопасно редактировать как текст";
        }
        else if (snapshot.Text.Length > MaxEditableChars)
        {
            editable = false;
            reason = "файл слишком длинный для редактирования в мини-IDE";
        }
        else if (hardLinkAlias)
        {
            editable = false;
            reason = "файл имеет несколько hard-link имён или их нельзя проверить";
        }

        return new WorkspaceDocument(relativePath, Path.GetFileName(relativePath), snapshot.Text, snapshot.Length, snapshot.LastWriteTimeUtc, snapshot.ContentFingerprint, editable, reason);
    }

    private static bool CanProveSingleFileName(string fullPath)
    {
        try
        {
            return !FileHardLinkInspector.HasMultipleNames(fullPath);
        }
        catch (ArtasException)
        {
            return false;
        }
    }

    private static bool IsEditableSuffix(string suffix) => EditableSuffixes.Contains(suffix);

    private static string NormalizeUserDirectoryPath(TrustedRoot root, string relativePath, bool mustExist)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Directory проекта должна задаваться относительным путём внутри доверенной папки.", relativePath);
        }

        var normalized = relativePath.Replace(Path.DirectorySeparatorChar, '/').Replace(Path.AltDirectorySeparatorChar, '/');
        if (normalized.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(IsHiddenInternalName))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Внутреннее состояние Git и резервных копий Artas не изменяется project-chat patch.", normalized);
        }

        var fullPath = SafePathResolver.ResolveWithin(root, normalized, mustExist: mustExist);
        if (mustExist && (!Directory.Exists(fullPath) || File.Exists(fullPath)))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Ожидалась существующая directory внутри доверенной папки проекта.", normalized);
        }

        return NormalizeRelativePath(root, fullPath);
    }

    private static string NormalizeUserDocumentPath(TrustedRoot root, string relativePath, bool rejectHardLinks, bool mustExist = true)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Файл проекта должен задаваться относительным путём внутри доверенной папки.", relativePath);
        }

        var normalized = relativePath.Replace(Path.DirectorySeparatorChar, '/').Replace(Path.AltDirectorySeparatorChar, '/');
        if (normalized.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(IsHiddenInternalName))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Внутреннее состояние Git и резервных копий Artas не редактируется в мини-IDE.", normalized);
        }

        var fullPath = SafePathResolver.ResolveWithin(root, normalized, mustExist: mustExist);
        if (mustExist && (!File.Exists(fullPath) || (File.GetAttributes(fullPath) & FileAttributes.Directory) != 0))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Ожидался существующий обычный файл внутри доверенной папки проекта.", normalized);
        }

        if (mustExist && rejectHardLinks && FileHardLinkInspector.HasMultipleNames(fullPath))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Файл имеет несколько hard-link имён; мини-IDE не редактирует такие alias неявно.", normalized);
        }

        return NormalizeRelativePath(root, fullPath);
    }

    private static string NormalizeRelativePath(TrustedRoot root, string fullPath) => Path.GetRelativePath(root.FullPath, fullPath).Replace(Path.DirectorySeparatorChar, '/').Replace(Path.AltDirectorySeparatorChar, '/');

    private static bool IsHiddenInternalName(string name) => string.Equals(name, ".artas", StringComparison.OrdinalIgnoreCase) || string.Equals(name, ".git", StringComparison.OrdinalIgnoreCase);
}
