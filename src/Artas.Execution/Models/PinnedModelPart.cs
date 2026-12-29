namespace Artas.Execution.Models;

public sealed record PinnedModelPart(string FileName, string Url, long SizeBytes, string Sha256);
