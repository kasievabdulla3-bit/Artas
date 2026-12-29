namespace Artas.Core.Audio;

public sealed record SpeechRecognitionModelArtifact(
    string Id,
    string Key,
    string Name,
    string FileName,
    string Url,
    long SizeBytes,
    string Sha256)
{
    public void ValidateDefinition()
    {
        if (string.IsNullOrWhiteSpace(Id) || string.IsNullOrWhiteSpace(Key) || string.IsNullOrWhiteSpace(Name)
            || string.IsNullOrWhiteSpace(FileName) || FileName.IndexOfAny(['/', '\\']) >= 0
            || !FileName.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)
            || !Uri.TryCreate(Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || SizeBytes <= 0 || Sha256.Length != 64)
        {
            throw new ArgumentException("Pinned speech recognition model metadata is invalid.");
        }

        try
        {
            _ = Convert.FromHexString(Sha256);
        }
        catch (FormatException error)
        {
            throw new ArgumentException("Pinned speech recognition model SHA-256 must be hexadecimal.", error);
        }
    }
}
