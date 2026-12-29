namespace Artas.AI.Runtime;

public sealed record RuntimeArtifact(
    string Backend,
    string Name,
    string FileName,
    string Url,
    long SizeBytes,
    string Sha256,
    string ServerSha256,
    string ServerImplSha256);
