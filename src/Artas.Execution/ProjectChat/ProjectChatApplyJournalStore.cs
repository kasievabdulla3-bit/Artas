using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Artas.Core.Errors;
using Artas.Core.Paths;

namespace Artas.Execution.ProjectChat;

internal static class ProjectChatApplyJournalStore
{
    public const int SchemaVersion = 1;
    public const string StatusActive = "active";
    public const string StatusCompleted = "completed";
    public const string StatusRollbackIncomplete = "rollback-incomplete";
    public const string EntryPending = "pending";
    public const string EntryWritten = "written";
    public const string EntryRolledBack = "rolled-back";
    public const string KindEdit = "edit";
    public const string KindCreate = "create";
    public const string KindCreateDirectory = "create-directory";
    private const int MaxJournalBytes = 64 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        AllowDuplicateProperties = false,
        AllowTrailingCommas = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static string JournalPath(TrustedRoot root) => Path.Combine(StorageDirectory(root, create: false), "apply.json");

    public static async Task<ProjectChatApplyJournal?> LoadAsync(TrustedRoot root, CancellationToken cancellationToken)
    {
        var path = JournalPath(root);
        if (!File.Exists(path))
        {
            return null;
        }

        var attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.Directory | FileAttributes.Device | FileAttributes.ReparsePoint)) != 0)
        {
            throw Invalid("Project-chat apply journal is not an ordinary safe file.");
        }

        var info = new FileInfo(path);
        if (info.Length is 0 or > MaxJournalBytes)
        {
            throw Invalid("Project-chat apply journal has an unsafe size and will not be trusted.");
        }

        string json;
        await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
        using (var reader = new StreamReader(stream, Encoding.UTF8))
        {
            json = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow, MaxDepth = 8 });
            return Parse(document.RootElement);
        }
        catch (JsonException ex)
        {
            throw Invalid("Project-chat apply journal is corrupt and will not be overwritten.", ex);
        }
    }

    public static async Task BeginAsync(TrustedRoot root, ProjectChatApplyJournal journal, CancellationToken cancellationToken)
    {
        Validate(journal);
        if (await LoadAsync(root, cancellationToken).ConfigureAwait(false) is not null)
        {
            throw new ArtasException(ArtasErrorCode.FileConflict, "Прежний project-chat patch apply остался незавершённым; сначала проверьте crash recovery state.");
        }

        await WriteAsync(root, journal, overwrite: false, cancellationToken).ConfigureAwait(false);
    }

    public static async Task ReplaceAsync(TrustedRoot root, ProjectChatApplyJournal journal, CancellationToken cancellationToken)
    {
        Validate(journal);
        await WriteAsync(root, journal, overwrite: true, cancellationToken).ConfigureAwait(false);
    }

    public static Task DeleteAsync(TrustedRoot root, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = JournalPath(root);
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        return Task.CompletedTask;
    }

    public static async Task<string> FingerprintAsync(TrustedRoot root, CancellationToken cancellationToken)
    {
        var path = JournalPath(root);
        if (!File.Exists(path))
        {
            return "missing";
        }

        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() + ":" + bytes.Length;
    }

    private static async Task WriteAsync(TrustedRoot root, ProjectChatApplyJournal journal, bool overwrite, CancellationToken cancellationToken)
    {
        var directory = StorageDirectory(root, create: true);
        var finalPath = Path.Combine(directory, "apply.json");
        var tempPath = Path.Combine(directory, ".apply-" + Guid.NewGuid().ToString("N") + ".tmp");
        var payload = JsonSerializer.SerializeToUtf8Bytes(journal, JsonOptions);
        try
        {
            await using (var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await output.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }


            File.Move(tempPath, finalPath, overwrite);
        }
        catch (IOException ex) when (!overwrite && File.Exists(finalPath))
        {
            throw new ArtasException(ArtasErrorCode.FileConflict, "Project-chat apply journal already exists; concurrent patch application is refused.", finalPath, ex);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    private static string StorageDirectory(TrustedRoot root, bool create)
    {
        var current = root.FullPath;
        foreach (var segment in new[] { ".artas", "project-chat" })
        {
            current = Path.Combine(current, segment);
            if (!Directory.Exists(current))
            {
                if (File.Exists(current))
                {
                    throw Invalid("Artas project-chat recovery path is occupied by a non-directory object.");
                }

                if (!create)
                {
                    continue;
                }

                Directory.CreateDirectory(current);
            }

            var attributes = File.GetAttributes(current);
            if ((attributes & (FileAttributes.Device | FileAttributes.ReparsePoint)) != 0 || (attributes & FileAttributes.Directory) == 0)
            {
                throw Invalid("Artas project-chat recovery storage crosses a symlink/reparse point or non-directory entry.");
            }
        }


        return current;
    }

    private static ProjectChatApplyJournal Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 6)
        {
            throw Invalid("Project-chat apply journal schema is unsupported.");
        }

        foreach (var property in root.EnumerateObject())
        {
            if (property.Name is not ("schemaVersion" or "id" or "proposalId" or "status" or "createdUnixMilliseconds" or "entries"))
            {
                throw Invalid("Project-chat apply journal contains unknown state and will not be trusted.");
            }
        }

        var entriesElement = Required(root, "entries");
        if (entriesElement.ValueKind != JsonValueKind.Array)
        {
            throw Invalid("Project-chat apply journal entries are malformed.");
        }

        var entries = new List<ProjectChatApplyJournalEntry>();
        foreach (var element in entriesElement.EnumerateArray())
        {
            entries.Add(ParseEntry(element));
        }

        var journal = new ProjectChatApplyJournal(
            RequiredInt32(root, "schemaVersion"),
            RequiredString(root, "id"),
            RequiredString(root, "proposalId"),
            RequiredString(root, "status"),
            RequiredInt64(root, "createdUnixMilliseconds"),
            entries);
        Validate(journal);
        return journal;
    }

    private static ProjectChatApplyJournalEntry ParseEntry(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Invalid("Project-chat apply journal entry is malformed.");
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!names.Add(property.Name))
            {
                throw Invalid("Project-chat apply journal entry contains duplicate state.");
            }

            if (property.Name is not ("kind" or "relativePath" or "originalContentFingerprint" or "originalLength" or "originalLastWriteTimeUtcTicks" or "proposedContentFingerprint" or "backupId" or "state" or "writtenLength" or "writtenLastWriteTimeUtcTicks" or "writtenContentFingerprint"))
            {
                throw Invalid("Project-chat apply journal entry contains unknown state.");
            }
        }

        return new ProjectChatApplyJournalEntry(
            RequiredString(element, "kind"),
            RequiredString(element, "relativePath"),
            OptionalString(element, "originalContentFingerprint"),
            OptionalInt64(element, "originalLength"),
            OptionalInt64(element, "originalLastWriteTimeUtcTicks"),
            OptionalString(element, "proposedContentFingerprint"),
            OptionalString(element, "backupId"),
            RequiredString(element, "state"),
            OptionalInt64(element, "writtenLength"),
            OptionalInt64(element, "writtenLastWriteTimeUtcTicks"),
            OptionalString(element, "writtenContentFingerprint"));
    }

    private static void Validate(ProjectChatApplyJournal journal)
    {
        if (journal.SchemaVersion != SchemaVersion || !ValidId(journal.Id) || !ValidId(journal.ProposalId)
            || journal.Status is not (StatusActive or StatusCompleted or StatusRollbackIncomplete)
            || journal.CreatedUnixMilliseconds < 0 || journal.Entries.Count is 0 or > ProjectChatLimits.MaxAttachments + ProjectChatLimits.MaxCreatedDirectories)
        {
            throw Invalid("Project-chat apply journal metadata is outside the audited bounded schema.");
        }

        var paths = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var entry in journal.Entries)
        {
            var validState = entry.State is EntryPending or EntryWritten or EntryRolledBack;
            if (!validState || !ValidRelativePath(entry.RelativePath) || !paths.Add(entry.RelativePath))
            {
                throw Invalid("Project-chat apply journal entry is outside the audited bounded schema.");
            }

            if (entry.Kind == KindEdit)
            {
                if (!ValidHash(entry.ProposedContentFingerprint) || !ValidHash(entry.OriginalContentFingerprint) || entry.OriginalLength is null or < 0
                    || entry.OriginalLastWriteTimeUtcTicks is null or < 0 || !ValidId(entry.BackupId))
                {
                    throw Invalid("Project-chat edit recovery proof is incomplete.");
                }
            }
            else if (entry.Kind == KindCreate)
            {
                if (!ValidHash(entry.ProposedContentFingerprint) || entry.OriginalContentFingerprint is not null || entry.OriginalLength is not null || entry.OriginalLastWriteTimeUtcTicks is not null || entry.BackupId is not null)
                {
                    throw Invalid("Project-chat create recovery entry contains edit-only state.");
                }
            }
            else if (entry.Kind == KindCreateDirectory)
            {
                if (entry.ProposedContentFingerprint is not null || entry.OriginalContentFingerprint is not null || entry.OriginalLength is not null || entry.OriginalLastWriteTimeUtcTicks is not null || entry.BackupId is not null)
                {
                    throw Invalid("Project-chat directory recovery entry contains file-only state.");
                }
            }
            else
            {
                throw Invalid("Project-chat apply journal entry kind is unsupported.");
            }

            if (entry.WrittenLength is < 0 || entry.WrittenLastWriteTimeUtcTicks is < 0
                || entry.WrittenContentFingerprint is not null && !ValidHash(entry.WrittenContentFingerprint))
            {
                throw Invalid("Project-chat apply journal write proof is malformed.");
            }
        }
    }

    private static JsonElement Required(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value : throw Invalid("Project-chat apply journal misses required state.");

    private static int RequiredInt32(JsonElement element, string name) =>
        Required(element, name).ValueKind == JsonValueKind.Number && Required(element, name).TryGetInt32(out var number) ? number : throw Invalid("Project-chat apply journal has invalid numeric state.");

    private static long RequiredInt64(JsonElement element, string name) =>
        Required(element, name).ValueKind == JsonValueKind.Number && Required(element, name).TryGetInt64(out var number) ? number : throw Invalid("Project-chat apply journal has invalid numeric state.");

    private static string RequiredString(JsonElement element, string name) =>
        Required(element, name).ValueKind == JsonValueKind.String ? Required(element, name).GetString() ?? string.Empty : throw Invalid("Project-chat apply journal has invalid string state.");

    private static string? OptionalString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? OptionalInt64(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;

    private static bool ValidId(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 100 && value.All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static bool ValidHash(string? value) =>
        value is { Length: 64 } && value.All(static c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static bool ValidRelativePath(string value) =>
        value.Length is > 0 and <= 500 && !value.Any(char.IsControl) && !value.Contains('\\', StringComparison.Ordinal)
        && !Path.IsPathRooted(value)
        && value.Split('/').All(static segment => segment.Length != 0
            && segment is not "." and not ".."
            && !string.Equals(segment, ".artas", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(segment, ".git", StringComparison.OrdinalIgnoreCase));

    private static ArtasException Invalid(string message, Exception? inner = null) =>
        new(ArtasErrorCode.BackupMetadataInvalid, message, technicalDetails: null, innerException: inner);
}
