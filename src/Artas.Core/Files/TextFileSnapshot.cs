namespace Artas.Core.Files;

public sealed record TextFileSnapshot(
    string Text,
    long Length,
    DateTimeOffset LastWriteTimeUtc,
    string ContentFingerprint);
