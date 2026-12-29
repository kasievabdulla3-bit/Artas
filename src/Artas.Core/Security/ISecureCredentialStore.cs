namespace Artas.Core.Security;

public interface ISecureCredentialStore
{
    string BackendName { get; }

    bool IsAvailable { get; }

    ReadResult Read(string key);

    bool TryWrite(string key, string value, out string failure);

    bool TryDelete(string key, out string failure);

    public enum ReadStatus
    {
        Found,
        NotFound,
        Unavailable,
        Error,
    }

    public readonly record struct ReadResult(ReadStatus Status, string? Value, string Error)
    {
        public static ReadResult Found(string value) => new(ReadStatus.Found, value, string.Empty);

        public static ReadResult NotFound() => new(ReadStatus.NotFound, null, string.Empty);

        public static ReadResult Unavailable(string error) => new(ReadStatus.Unavailable, null, error);

        public static ReadResult Failure(string error) => new(ReadStatus.Error, null, error);
    }
}
