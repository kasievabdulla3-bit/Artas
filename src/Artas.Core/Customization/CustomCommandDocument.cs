namespace Artas.Core.Customization;

public sealed record CustomCommandDocument(bool Exists, string RawText, int CommandCount, string? Error, string StorePath);
