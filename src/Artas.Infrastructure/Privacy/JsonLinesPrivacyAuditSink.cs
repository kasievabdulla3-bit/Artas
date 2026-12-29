using System.Text.Json;
using System.Text.Json.Nodes;
using Artas.Core.Privacy;
using Artas.Core.Security;
using Artas.Infrastructure.Files;

namespace Artas.Infrastructure.Privacy;

public sealed class JsonLinesPrivacyAuditSink(string filePath) : IPrivacyAuditSink, IPrivacyAuditEventReader
{
    private const long MaxBytes = 256 * 1024;
    private const int MaxLineChars = 20000;
    private readonly object _sync = new();

    public void Record(TransmissionDecision decision)
    {
        lock (_sync)
        {
            var directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var record = new
            {
                ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0,
                allowed = decision.Allowed,
                provider = decision.Provider,
                purpose = decision.Purpose,
                mode = decision.Mode,
                original_chars = decision.OriginalChars,
                transmitted_chars = decision.TransmittedChars,
                findings = decision.Findings.Select(finding => new { kind = finding.Kind, count = finding.Count }).ToArray(),
                redactions = decision.Redactions,
                reason = decision.Reason,
                payload_hash = decision.PayloadFingerprint,
                contains_file_context = decision.ContainsFileContext,
                contains_memory_context = decision.ContainsMemoryContext,
                minimized = decision.Minimized,
                correlation_id = decision.CorrelationId,
            };
            File.AppendAllText(filePath, JsonSerializer.Serialize(record) + '\n');
            var info = new FileInfo(filePath);
            if (info.Length <= MaxBytes)
            {
                return;
            }

            var lines = BoundedJsonLinesReader.ReadTailLines(filePath, MaxBytes, out var pruneReadError, out _);
            if (pruneReadError)
            {
                return;
            }

            var kept = new List<string>();
            long bytes = 0;
            foreach (var line in lines.Reverse())
            {
                var size = System.Text.Encoding.UTF8.GetByteCount(line) + 1L;
                if (bytes + size > MaxBytes)
                {
                    break;
                }

                kept.Insert(0, line);
                bytes += size;
            }

            var droppedLines = lines.Length - kept.Count;
            var markerLine = RetentionMarker(droppedLines);
            var markerBytes = System.Text.Encoding.UTF8.GetByteCount(markerLine) + 1L;
            while (bytes + markerBytes > MaxBytes && kept.Count != 0)
            {
                bytes -= System.Text.Encoding.UTF8.GetByteCount(kept[0]) + 1L;
                kept.RemoveAt(0);
                droppedLines++;
                markerLine = RetentionMarker(droppedLines);
                markerBytes = System.Text.Encoding.UTF8.GetByteCount(markerLine) + 1L;
            }

            kept.Insert(0, markerLine);

            var tempPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tempPath, string.Join('\n', kept) + '\n');
                File.Move(tempPath, filePath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
        }
    }

    public PrivacyAuditSnapshot ReadRecent(int limit)
    {
        limit = Math.Clamp(limit, 1, 100);
        string[] lines;
        bool truncated;
        lock (_sync)
        {
            lines = BoundedJsonLinesReader.ReadTailLines(filePath, MaxBytes, out var readError, out truncated).TakeLast(1000).ToArray();
            if (readError)
            {
                return new PrivacyAuditSnapshot([], 0, true);
            }
        }

        var events = new List<PrivacyAuditEvent>();
        var invalidLines = 0;
        var retentionMarkers = 0;
        foreach (var line in lines)
        {
            if (IsRetentionMarker(line))
            {
                retentionMarkers++;
            }
            else if (TryParseEvent(line, out var auditEvent))
            {
                events.Add(auditEvent);
            }
            else
            {
                invalidLines++;
            }
        }

        return new PrivacyAuditSnapshot(events.TakeLast(limit).Reverse().ToArray(), invalidLines, false, truncated, retentionMarkers > 0, retentionMarkers);
    }

    private static string RetentionMarker(int droppedLines)
    {
        var marker = new
        {
            type = "retention_marker",
            ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0,
            reason = "size_limit",
            dropped_tail_lines = Math.Max(0, droppedLines),
            dropped_count_exact = false,
        };
        return JsonSerializer.Serialize(marker);
    }

    private static bool IsRetentionMarker(string line)
    {
        if (!line.Contains("\"type\":\"retention_marker\"", StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            if (JsonNode.Parse(line) is not JsonObject marker)
            {
                return false;
            }

            var type = ReadText(marker, 40, "type");
            var reason = ReadText(marker, 80, "reason");
            var timestamp = ReadNumber(marker, "ts");
            var dropped = ReadCount(marker, "dropped_tail_lines");
            var exact = ReadBoolean(marker, "dropped_count_exact");
            return type == "retention_marker" && reason == "size_limit" && timestamp is not null && dropped >= 0 && exact is not null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryParseEvent(string line, out PrivacyAuditEvent auditEvent)
    {
        auditEvent = null!;
        if (string.IsNullOrWhiteSpace(line) || line.Length > MaxLineChars)
        {
            return false;
        }

        try
        {
            if (JsonNode.Parse(line) is not JsonObject record)
            {
                return false;
            }

            var timestampSeconds = ReadNumber(record, "ts");
            var allowed = ReadBoolean(record, "allowed", "Allowed");
            var provider = ReadText(record, 80, "provider", "Provider");
            var purpose = ReadText(record, 120, "purpose", "Purpose");
            var mode = ReadText(record, 40, "mode", "Mode");
            var reason = ReadText(record, 320, "reason", "Reason");
            var fingerprint = ReadText(record, 80, "payload_hash", "PayloadFingerprint") ?? string.Empty;
            var originalChars = ReadCount(record, "original_chars", "OriginalChars");
            var transmittedChars = ReadCount(record, "transmitted_chars", "TransmittedChars");
            var redactions = ReadCount(record, "redactions", "Redactions");
            var containsFileContext = ReadBoolean(record, "contains_file_context", "ContainsFileContext");
            var containsMemoryContext = ReadBoolean(record, "contains_memory_context", "ContainsMemoryContext");
            var minimized = ReadBoolean(record, "minimized", "Minimized");
            var correlationId = ReadText(record, 80, "correlation_id", "CorrelationId");
            if (timestampSeconds is null || allowed is null || provider is null || purpose is null || mode is null || reason is null)
            {
                return false;
            }

            var findings = ReadFindings(record);
            if (findings is null)
            {
                return false;
            }

            var milliseconds = (long)Math.Round(timestampSeconds.Value * 1000, MidpointRounding.AwayFromZero);
            auditEvent = new PrivacyAuditEvent(
                DateTimeOffset.FromUnixTimeMilliseconds(milliseconds),
                allowed.Value,
                provider,
                purpose,
                mode,
                originalChars,
                transmittedChars,
                findings,
                redactions,
                reason,
                fingerprint,
                containsFileContext,
                containsMemoryContext,
                minimized,
                correlationId);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static List<SecretFinding>? ReadFindings(JsonObject record)
    {
        var node = record["findings"] ?? record["Findings"];
        if (node is null)
        {
            return [];
        }

        if (node is not JsonArray array || array.Count > 32)
        {
            return null;
        }

        var findings = new List<SecretFinding>();
        foreach (var item in array)
        {
            if (item is not JsonObject finding)
            {
                return null;
            }

            var kind = ReadText(finding, 60, "kind", "Kind");
            var countNode = finding["count"] ?? finding["Count"];
            if (kind is null || countNode is not JsonValue countValue || !countValue.TryGetValue<int>(out var count) || count < 1)
            {
                return null;
            }

            findings.Add(new SecretFinding(kind, Math.Min(count, 1000)));
        }

        return findings;
    }

    private static double? ReadNumber(JsonObject record, params string[] names)
    {
        foreach (var name in names)
        {
            if (record[name] is JsonValue value && value.TryGetValue<double>(out var number) && number >= 0 && number < 253402300799)
            {
                return number;
            }
        }

        return null;
    }

    private static bool? ReadBoolean(JsonObject record, params string[] names)
    {
        foreach (var name in names)
        {
            if (record[name] is JsonValue value && value.TryGetValue<bool>(out var boolean))
            {
                return boolean;
            }
        }

        return null;
    }

    private static int ReadCount(JsonObject record, params string[] names)
    {
        foreach (var name in names)
        {
            if (record[name] is JsonValue value && value.TryGetValue<int>(out var number) && number >= 0)
            {
                return Math.Min(number, 100000000);
            }
        }

        return 0;
    }

    private static string? ReadText(JsonObject record, int maxChars, params string[] names)
    {
        foreach (var name in names)
        {
            if (record[name] is JsonValue value && value.TryGetValue<string>(out var text))
            {
                return ExternalTextSanitizer.SanitizeSingleLine(PrivacyGateway.Redact(text).Text, maxChars);
            }
        }

        return null;
    }

}
