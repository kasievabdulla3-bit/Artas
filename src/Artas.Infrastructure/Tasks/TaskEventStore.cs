using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Artas.Core.Privacy;
using Artas.Core.Security;
using Artas.Core.Tasks;
using Artas.Infrastructure.Files;

namespace Artas.Infrastructure.Tasks;

public sealed class TaskEventStore : ITaskHistoryStore
{
    private const long MaxLogBytes = 1024 * 1024;
    private const int RetainedLinesOnPrune = 2000;
    private readonly object _gate = new();
    private readonly string _path;

    public TaskEventStore(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException("Task event log path must be absolute.", nameof(path));
        }

        _path = path;
    }

    public string PathValue => _path;

    public void RecordObjective(string runId, string objective)
    {
        Append(new JsonObject
        {
            ["ts"] = DateTimeOffset.UtcNow.ToString("O"),
            ["run_id"] = runId,
            ["kind"] = "objective_received",
            ["objective"] = Clean(objective, 300),
        });
    }

    public void RecordPlanned(string runId, IReadOnlyList<string> steps, bool plannerFallback, IReadOnlyDictionary<int, IReadOnlyList<int>>? dependencies = null)
    {
        var array = new JsonArray();
        foreach (var step in steps.Take(20))
        {
            array.Add(Clean(step, 300));
        }

        var dependencyObject = new JsonObject();
        if (dependencies is not null)
        {
            foreach (var pair in dependencies.OrderBy(pair => pair.Key).Where(pair => pair.Key is >= 1 and <= 100).Take(20))
            {
                var dependencyArray = new JsonArray();
                foreach (var dependency in pair.Value.Where(dependency => dependency is >= 1 and <= 100).Take(32).Distinct().OrderBy(dependency => dependency))
                {
                    dependencyArray.Add(dependency);
                }

                dependencyObject[pair.Key.ToString(System.Globalization.CultureInfo.InvariantCulture)] = dependencyArray;
            }
        }

        Append(new JsonObject
        {
            ["ts"] = DateTimeOffset.UtcNow.ToString("O"),
            ["run_id"] = runId,
            ["kind"] = "planned",
            ["steps"] = array,
            ["dependencies"] = dependencyObject,
            ["planner_fallback"] = plannerFallback,
        });
    }

    public void RecordStepFinished(string runId, int stepNumber, int stepsTotal, string tool, string status, long durationMs, string? verificationDetail = null)
    {
        var record = new JsonObject
        {
            ["ts"] = DateTimeOffset.UtcNow.ToString("O"),
            ["run_id"] = runId,
            ["kind"] = "step_finished",
            ["step"] = Math.Clamp(stepNumber, 1, 100),
            ["steps_total"] = Math.Clamp(stepsTotal, 0, 100),
            ["tool"] = Clean(tool, 80),
            ["status"] = Clean(status, 40),
            ["duration_ms"] = Math.Max(0, durationMs),
        };
        if (!string.IsNullOrWhiteSpace(verificationDetail))
        {
            record["verification"] = Clean(verificationDetail, 240);
        }

        Append(record);
    }

    public void RecordFinished(string runId, string status, int stepsDone, int stepsTotal, long durationMs)
    {
        Append(new JsonObject
        {
            ["ts"] = DateTimeOffset.UtcNow.ToString("O"),
            ["run_id"] = runId,
            ["kind"] = "run_finished",
            ["status"] = status,
            ["steps_done"] = Math.Max(0, stepsDone),
            ["steps_total"] = Math.Max(0, stepsTotal),
            ["duration_ms"] = Math.Max(0, durationMs),
        });
    }

    public DateTimeOffset? RunStartedAt(string runId)
    {
        lock (_gate)
        {
            foreach (var line in ReadLinesUnsafe(out _).Reverse())
            {
                if (!TryParse(line, out var record) || record is null || ReadString(record, "run_id") != runId || ReadString(record, "kind") != "objective_received")
                {
                    continue;
                }

                if (TryReadTimestamp(record, out var timestamp))
                {
                    return timestamp;
                }
            }
        }

        return null;
    }

    public IReadOnlyList<TaskRunSummary> RecentRuns(int limit) => ReadRecent(limit).Runs;

    public TaskHistorySnapshot ReadRecent(int limit)
    {
        limit = Math.Clamp(limit, 1, 50);
        var runs = new Dictionary<string, MutableRun>(StringComparer.Ordinal);
        var order = new List<string>();
        var invalidLines = 0;
        bool readError;
        bool truncated;
        string[] lines;
        lock (_gate)
        {
            lines = ReadLinesUnsafe(out readError, out truncated).TakeLast(2500).ToArray();
        }

        foreach (var line in lines)
        {
            if (!TryParse(line, out var record) || record is null)
            {
                invalidLines++;
                continue;
            }

            var runId = Clean(ReadString(record, "run_id") ?? string.Empty, 80);
            var kind = ReadString(record, "kind");
            if (runId.Length == 0 || string.IsNullOrWhiteSpace(kind))
            {
                invalidLines++;
                continue;
            }

            if (!runs.TryGetValue(runId, out var run))
            {
                run = new MutableRun(runId);
                runs[runId] = run;
                order.Add(runId);
            }

            var hasTimestamp = TryReadTimestamp(record, out var timestamp);
            if (kind == "objective_received")
            {
                run.Objective = Clean(ReadString(record, "objective") ?? string.Empty, 300);
                run.StartedAt = hasTimestamp ? timestamp : null;
            }
            else if (kind == "planned")
            {
                run.PlannerFallback = ReadBoolean(record, "planner_fallback");
                if (record["steps"] is JsonArray steps && steps.Count <= 20)
                {
                    run.PlannedSteps = steps.Select(step => step is JsonValue value && value.TryGetValue<string>(out var text) ? Clean(text, 300) : string.Empty).Where(step => step.Length != 0).ToArray();
                    run.StepsTotal = run.PlannedSteps.Length;
                }

                run.Dependencies.Clear();
                if (record["dependencies"] is JsonObject dependencyObject && dependencyObject.Count <= 20)
                {
                    foreach (var pair in dependencyObject)
                    {
                        if (!int.TryParse(pair.Key, out var stepNumber) || stepNumber is < 1 or > 100 || pair.Value is not JsonArray dependencyArray || dependencyArray.Count > 32)
                        {
                            continue;
                        }

                        var parsed = dependencyArray.Select(dependency => dependency is JsonValue value && value.TryGetValue<int>(out var dependencyNumber) && dependencyNumber is >= 1 and <= 100 ? dependencyNumber : 0).Where(dependency => dependency != 0).Distinct().OrderBy(dependency => dependency).ToArray();
                        run.Dependencies[stepNumber] = parsed;
                    }
                }
            }
            else if (kind == "step_finished")
            {
                var stepNumber = ReadInt(record, "step");
                if (stepNumber >= 1 && stepNumber <= 100)
                {
                    run.StepResults.TryGetValue(stepNumber, out var previous);
                    run.StepResults[stepNumber] = new MutableStepResult(
                        Clean(ReadString(record, "tool") ?? string.Empty, 80),
                        Clean(ReadString(record, "status") ?? string.Empty, 40),
                        (previous?.DurationMs ?? 0) + ReadInt64(record, "duration_ms"),
                        ReadString(record, "verification") is { } verification ? Clean(verification, 240) : null);
                }
            }
            else if (kind == "run_finished")
            {
                run.Status = Clean(ReadString(record, "status") ?? "running", 40);
                run.StepsDone = ReadInt(record, "steps_done");
                var total = ReadInt(record, "steps_total");
                run.StepsTotal = total != 0 ? total : run.StepsTotal;
                run.DurationMs = ReadInt64(record, "duration_ms");
                run.FinishedAt = hasTimestamp ? timestamp : null;
            }
        }

        var summaries = order.Select(id => runs[id]).Where(run => run.Objective.Length != 0).TakeLast(limit).Reverse().Select(run => run.ToSummary()).ToArray();
        return new TaskHistorySnapshot(summaries, invalidLines, readError, truncated);
    }

    public string CurrentFingerprint()
    {
        lock (_gate)
        {
            return ComputeFingerprintUnsafe();
        }
    }

    public bool ClearIfUnchanged(string expectedFingerprint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedFingerprint);
        lock (_gate)
        {
            if (!string.Equals(ComputeFingerprintUnsafe(), expectedFingerprint, StringComparison.Ordinal))
            {
                return false;
            }

            if (File.Exists(_path))
            {
                File.Delete(_path);
            }

            return true;
        }
    }

    private string ComputeFingerprintUnsafe()
    {
        if (!File.Exists(_path))
        {
            return "missing";
        }

        var info = new FileInfo(_path);
        using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        return info.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + hash;
    }

    private void Append(JsonObject record)
    {
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.AppendAllText(_path, record.ToJsonString() + '\n');
                PruneIfNeeded();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private void PruneIfNeeded()
    {
        FileInfo info;
        try
        {
            info = new FileInfo(_path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        if (!info.Exists || info.Length <= MaxLogBytes)
        {
            return;
        }

        try
        {
            var lines = ReadLinesUnsafe(out _, out _).TakeLast(RetainedLinesOnPrune).ToArray();
            var temporary = _path + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllLines(temporary, lines);
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private string[] ReadLinesUnsafe(out bool readError) => ReadLinesUnsafe(out readError, out _);

    private string[] ReadLinesUnsafe(out bool readError, out bool truncated) =>
        BoundedJsonLinesReader.ReadTailLines(_path, MaxLogBytes, out readError, out truncated);


    private static bool TryParse(string line, out JsonObject? record)
    {
        record = null;
        if (string.IsNullOrWhiteSpace(line) || line.Length > 20000)
        {
            return false;
        }

        try
        {
            record = JsonNode.Parse(line) as JsonObject;
            return record is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryReadTimestamp(JsonObject record, out DateTimeOffset timestamp) =>
        DateTimeOffset.TryParse(ReadString(record, "ts"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out timestamp);

    private static string? ReadString(JsonObject? record, string key)
    {
        if (record is null || record[key] is not JsonValue value)
        {
            return null;
        }

        return value.TryGetValue<string>(out var text) ? text : null;
    }

    private static bool ReadBoolean(JsonObject record, string key) =>
        record[key] is JsonValue value && value.TryGetValue<bool>(out var boolean) && boolean;

    private static int ReadInt(JsonObject record, string key) =>
        record[key]?.GetValueKind() == JsonValueKind.Number && record[key]!.AsValue().TryGetValue<int>(out var value) && value >= 0 ? value : 0;

    private static long ReadInt64(JsonObject record, string key) =>
        record[key]?.GetValueKind() == JsonValueKind.Number && record[key]!.AsValue().TryGetValue<long>(out var value) && value >= 0 ? value : 0;

    private static string Clean(string value, int maxChars) =>
        ExternalTextSanitizer.SanitizeSingleLine(PrivacyGateway.Redact(value).Text, maxChars);

    private sealed class MutableStepResult(string tool, string status, long durationMs, string? verificationDetail)
    {
        public string Tool { get; } = tool;
        public string Status { get; } = status;
        public long DurationMs { get; } = durationMs;
        public string? VerificationDetail { get; } = verificationDetail;
    }

    private sealed class MutableRun(string id)
    {
        public string Id { get; } = id;
        public string Objective { get; set; } = string.Empty;
        public string Status { get; set; } = "running";
        public int StepsDone { get; set; }
        public int StepsTotal { get; set; }
        public long DurationMs { get; set; }
        public bool PlannerFallback { get; set; }
        public DateTimeOffset? StartedAt { get; set; }
        public DateTimeOffset? FinishedAt { get; set; }
        public string[] PlannedSteps { get; set; } = [];
        public Dictionary<int, int[]> Dependencies { get; } = [];
        public Dictionary<int, MutableStepResult> StepResults { get; } = [];

        public TaskRunSummary ToSummary()
        {
            var steps = new List<TaskRunStepSummary>();
            for (var index = 0; index < PlannedSteps.Length; index++)
            {
                var number = index + 1;
                StepResults.TryGetValue(number, out var result);
                steps.Add(new TaskRunStepSummary(number, PlannedSteps[index], result?.Tool, result?.Status, result?.DurationMs, result?.VerificationDetail, Dependencies.TryGetValue(number, out var dependencies) ? dependencies : null));
            }

            foreach (var pair in StepResults.Where(pair => pair.Key > PlannedSteps.Length).OrderBy(pair => pair.Key))
            {
                steps.Add(new TaskRunStepSummary(pair.Key, string.Empty, pair.Value.Tool, pair.Value.Status, pair.Value.DurationMs, pair.Value.VerificationDetail));
            }

            return new TaskRunSummary(Id, Objective, Status, StepsDone, StepsTotal, DurationMs, PlannerFallback, StartedAt, FinishedAt, steps);
        }
    }
}
