namespace Artas.Core.Memory;

public sealed record LocalMemoryFact(string Key, string Value, DateTimeOffset SavedAt);

public sealed record LocalMemoryTask(string Objective, bool Success, int Steps, string Route, IReadOnlyList<string> Tools, DateTimeOffset SavedAt);

public sealed record LocalMemorySnapshot(IReadOnlyDictionary<string, LocalMemoryFact> Facts, IReadOnlyList<LocalMemoryTask> Tasks, bool IsCorrupt = false, string? CorruptContentFingerprint = null);
