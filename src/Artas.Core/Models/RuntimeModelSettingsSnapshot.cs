namespace Artas.Core.Models;

public sealed record RuntimeModelSettingsSnapshot(string SelectionMode, string ModelPath, string FastModelPath, bool FastModelEnabled);
