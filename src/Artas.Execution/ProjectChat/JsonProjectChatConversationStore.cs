using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Artas.Execution.ProjectChat;

public sealed class JsonProjectChatConversationStore : IProjectChatConversationStore
{
    private const int SchemaVersion = 1;
    private const long MaxStoreBytes = 1024 * 1024;
    private readonly string _path;
    private readonly object _gate = new();
    private bool _writeBlocked;

    public JsonProjectChatConversationStore(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException("Project chat conversation store path must be absolute.", nameof(path));
        }

        _path = path;
    }

    public ProjectChatConversationStoreLoadResult Load()
    {
        lock (_gate)
        {
            if (!File.Exists(_path))
            {
                return new ProjectChatConversationStoreLoadResult([], false, string.Empty);
            }

            try
            {
                byte[] bytes;
                using (var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (stream.Length == 0 || stream.Length > MaxStoreBytes)
                    {
                        return CorruptLocked("Project chat conversation store пуст или превышает bounded local size.");
                    }

                    bytes = new byte[stream.Length];
                    stream.ReadExactly(bytes);
                }

                using var document = JsonDocument.Parse(bytes);
                if (!TryReadConversations(document.RootElement, out var conversations))
                {
                    return CorruptLocked("Project chat conversation store повреждён или имеет неподдерживаемую схему.");
                }

                return new ProjectChatConversationStoreLoadResult(conversations, false, string.Empty);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException or FormatException)
            {
                return CorruptLocked("Project chat conversation store не удалось прочитать как валидный bounded JSON.");
            }
        }
    }

    public bool TrySave(IReadOnlyList<ProjectChatStoredConversation> conversations, out string diagnostic)
    {
        ArgumentNullException.ThrowIfNull(conversations);
        lock (_gate)
        {
            if (_writeBlocked)
            {
                diagnostic = "Project chat persistence остановлена, потому что повреждённый store не удалось переместить в quarantine; данные не перезаписываются.";
                return false;
            }

            if (conversations.Count > ProjectChatLimits.MaxConversations)
            {
                diagnostic = "Project chat persistence отклонена: слишком много conversations.";
                return false;
            }

            var root = new JsonObject
            {
                ["schema_version"] = SchemaVersion,
                ["conversations"] = new JsonArray(),
            };
            var array = root["conversations"]!.AsArray();
            foreach (var conversation in conversations)
            {
                if (!IsValidConversation(conversation))
                {
                    diagnostic = "Project chat persistence отклонена: conversation вне bounded schema.";
                    return false;
                }

                var item = new JsonObject
                {
                    ["id"] = conversation.Id,
                    ["title"] = conversation.Title,
                    ["root_path"] = conversation.RootPath,
                    ["omitted_older_messages"] = conversation.OmittedOlderMessages,
                    ["created_at"] = conversation.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture),
                    ["last_activity_at"] = conversation.LastActivityUtc.ToString("O", CultureInfo.InvariantCulture),
                    ["messages"] = new JsonArray(),
                };
                var messages = item["messages"]!.AsArray();
                foreach (var message in conversation.Messages)
                {
                    var messageItem = new JsonObject
                    {
                        ["role"] = message.Role,
                        ["text"] = message.Text,
                        ["created_at"] = message.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture),
                        ["proposal_id"] = message.ProposalId,
                        ["attachments"] = new JsonArray(),
                    };
                    var attachments = messageItem["attachments"]!.AsArray();
                    foreach (var attachment in message.Attachments)
                    {
                        attachments.Add(new JsonObject
                        {
                            ["path"] = attachment.RelativePath,
                            ["start"] = attachment.SelectionStart,
                            ["end"] = attachment.SelectionEnd,
                        });
                    }

                    messages.Add(messageItem);
                }

                array.Add(item);
            }

            var json = root.ToJsonString();
            if (System.Text.Encoding.UTF8.GetByteCount(json) > MaxStoreBytes)
            {
                diagnostic = "Project chat persistence отклонена: bounded local store превысил 1 MiB.";
                return false;
            }

            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var options = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                };

                using (var stream = new FileStream(temp, options))
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write(json);
                    writer.Flush();
                    stream.Flush(flushToDisk: true);
                }

                File.Move(temp, _path, overwrite: true);
                diagnostic = string.Empty;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                diagnostic = "Project chat persistence недоступна: локальный store не удалось записать атомарно.";
                return false;
            }
            finally
            {
                try
                {
                    if (File.Exists(temp))
                    {
                        File.Delete(temp);
                    }
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private ProjectChatConversationStoreLoadResult CorruptLocked(string diagnostic)
    {
        var quarantine = _path + ".corrupt";
        try
        {
            if (File.Exists(quarantine))
            {
                quarantine = _path + ".corrupt-" + Guid.NewGuid().ToString("N");
            }

            File.Move(_path, quarantine);
            return new ProjectChatConversationStoreLoadResult([], true, diagnostic + " Файл перемещён в local quarantine, новая история начнётся пустой.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _writeBlocked = true;
            return new ProjectChatConversationStoreLoadResult([], true, diagnostic + " Не удалось переместить повреждённый файл, поэтому persistence отключена до ручного удаления store.");
        }
    }

    private static bool TryReadConversations(JsonElement root, out IReadOnlyList<ProjectChatStoredConversation> conversations)
    {
        conversations = [];
        if (root.ValueKind != JsonValueKind.Object
            || !HasExactProperties(root, "schema_version", "conversations")
            || !root.TryGetProperty("schema_version", out var versionElement)
            || versionElement.ValueKind != JsonValueKind.Number
            || !versionElement.TryGetInt32(out var version)
            || version != SchemaVersion
            || !root.TryGetProperty("conversations", out var conversationsElement)
            || conversationsElement.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var items = conversationsElement.EnumerateArray().Take(ProjectChatLimits.MaxConversations + 1).ToArray();
        if (items.Length > ProjectChatLimits.MaxConversations)
        {
            return false;
        }

        var result = new List<ProjectChatStoredConversation>(items.Length);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (!TryReadConversation(item, out var conversation) || !ids.Add(conversation.Id))
            {
                return false;
            }

            result.Add(conversation);
        }

        conversations = result;
        return true;
    }

    private static bool TryReadConversation(JsonElement item, out ProjectChatStoredConversation conversation)
    {
        conversation = null!;
        if (item.ValueKind != JsonValueKind.Object
            || !HasExactProperties(item, "id", "title", "root_path", "omitted_older_messages", "created_at", "last_activity_at", "messages")
            || !TryReadBoundedString(item, "id", 64, out var id)
            || !TryReadBoundedString(item, "title", ProjectChatLimits.MaxConversationTitleChars, out var title)
            || !TryReadBoundedString(item, "root_path", 1000, out var rootPath)
            || !Path.IsPathFullyQualified(rootPath)
            || !TryReadInt(item, "omitted_older_messages", 0, 10000, out var omitted)
            || !TryReadTimestamp(item, "created_at", out var createdAt)
            || !TryReadTimestamp(item, "last_activity_at", out var lastActivityAt)
            || !item.TryGetProperty("messages", out var messagesElement)
            || messagesElement.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var messageElements = messagesElement.EnumerateArray().Take(ProjectChatLimits.MaxConversationMessages + 1).ToArray();
        if (messageElements.Length > ProjectChatLimits.MaxConversationMessages)
        {
            return false;
        }

        var messages = new List<ProjectChatConversationMessage>(messageElements.Length);
        foreach (var messageElement in messageElements)
        {
            if (!TryReadMessage(messageElement, out var message))
            {
                return false;
            }

            messages.Add(message);
        }

        conversation = new ProjectChatStoredConversation(id, title, rootPath, messages, omitted, createdAt, lastActivityAt);
        return IsValidConversation(conversation);
    }

    private static bool TryReadMessage(JsonElement item, out ProjectChatConversationMessage message)
    {
        message = null!;
        if (item.ValueKind != JsonValueKind.Object
            || !HasExactProperties(item, "role", "text", "created_at", "proposal_id", "attachments")
            || !TryReadBoundedString(item, "role", 16, out var role)
            || role is not ("user" or "assistant")
            || !TryReadBoundedString(item, "text", ProjectChatLimits.MaxAnswerChars, out var text, allowWhitespace: true)
            || !TryReadTimestamp(item, "created_at", out var createdAt)
            || !item.TryGetProperty("proposal_id", out var proposalElement)
            || !(proposalElement.ValueKind == JsonValueKind.Null || (proposalElement.ValueKind == JsonValueKind.String && (proposalElement.GetString()?.Length ?? 0) <= 64))
            || !item.TryGetProperty("attachments", out var attachmentsElement)
            || attachmentsElement.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var attachmentElements = attachmentsElement.EnumerateArray().Take(ProjectChatLimits.MaxAttachments + 1).ToArray();
        if (attachmentElements.Length > ProjectChatLimits.MaxAttachments)
        {
            return false;
        }

        var attachments = new List<ProjectChatAttachment>(attachmentElements.Length);
        foreach (var attachmentElement in attachmentElements)
        {
            if (!TryReadAttachment(attachmentElement, out var attachment))
            {
                return false;
            }

            attachments.Add(attachment);
        }

        message = new ProjectChatConversationMessage(role, text, createdAt, attachments, proposalElement.ValueKind == JsonValueKind.String ? proposalElement.GetString() : null);
        return true;
    }

    private static bool TryReadAttachment(JsonElement item, out ProjectChatAttachment attachment)
    {
        attachment = null!;
        if (item.ValueKind != JsonValueKind.Object
            || !HasExactProperties(item, "path", "start", "end")
            || !TryReadBoundedString(item, "path", 500, out var path)
            || Path.IsPathFullyQualified(path)
            || !item.TryGetProperty("start", out var startElement)
            || !item.TryGetProperty("end", out var endElement))
        {
            return false;
        }

        int? start = null;
        int? end = null;
        if (startElement.ValueKind != JsonValueKind.Null)
        {
            if (startElement.ValueKind != JsonValueKind.Number || !startElement.TryGetInt32(out var value) || value < 0)
            {
                return false;
            }

            start = value;
        }

        if (endElement.ValueKind != JsonValueKind.Null)
        {
            if (endElement.ValueKind != JsonValueKind.Number || !endElement.TryGetInt32(out var value) || value < 0)
            {
                return false;
            }

            end = value;
        }

        if ((start is null) != (end is null) || (start is not null && end <= start) || (end - start > ProjectChatLimits.MaxSelectionChars))
        {
            return false;
        }

        attachment = new ProjectChatAttachment(path, start, end);
        return true;
    }

    private static bool IsValidConversation(ProjectChatStoredConversation conversation) =>
        !string.IsNullOrWhiteSpace(conversation.Id)
        && conversation.Id.Length <= 64
        && !conversation.Id.Any(char.IsControl)
        && !string.IsNullOrWhiteSpace(conversation.Title)
        && conversation.Title.Length <= ProjectChatLimits.MaxConversationTitleChars
        && !conversation.Title.Any(char.IsControl)
        && Path.IsPathFullyQualified(conversation.RootPath)
        && conversation.RootPath.Length <= 1000
        && !conversation.RootPath.Any(char.IsControl)
        && conversation.OmittedOlderMessages is >= 0 and <= 10000
        && conversation.Messages.Count <= ProjectChatLimits.MaxConversationMessages
        && conversation.Messages.All(message =>
            message.Role is "user" or "assistant"
            && message.Text.Length <= ProjectChatLimits.MaxAnswerChars
            && message.Attachments.Count <= ProjectChatLimits.MaxAttachments);

    private static bool TryReadBoundedString(JsonElement item, string property, int maxChars, out string value, bool allowWhitespace = false)
    {
        value = string.Empty;
        return item.TryGetProperty(property, out var element)
            && element.ValueKind == JsonValueKind.String
            && element.GetString() is { } text
            && text.Length <= maxChars
            && !text.Any(character => char.IsControl(character) && !(allowWhitespace && character is '\r' or '\n' or '\t'))
            && (value = text) is not null;
    }

    private static bool TryReadInt(JsonElement item, string property, int min, int max, out int value)
    {
        value = 0;
        return item.TryGetProperty(property, out var element)
            && element.ValueKind == JsonValueKind.Number
            && element.TryGetInt32(out value)
            && value >= min
            && value <= max;
    }

    private static bool TryReadTimestamp(JsonElement item, string property, out DateTimeOffset timestamp)
    {
        timestamp = default;
        return item.TryGetProperty(property, out var element)
            && element.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(element.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out timestamp);
    }

    private static bool HasExactProperties(JsonElement item, params string[] names)
    {
        var expected = new HashSet<string>(names, StringComparer.Ordinal);
        var actual = item.EnumerateObject().Select(property => property.Name).ToArray();
        return actual.Length == expected.Count && actual.All(expected.Contains);
    }
}
