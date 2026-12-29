namespace Artas.Core.Errors;

public sealed class ArtasException : Exception
{
    public ArtasException(
        ArtasErrorCode code,
        string userMessage,
        string? technicalDetails = null,
        Exception? innerException = null)
        : base(userMessage, innerException)
    {
        Code = code;
        UserMessage = userMessage;
        TechnicalDetails = technicalDetails;
    }

    public ArtasErrorCode Code { get; }

    public string UserMessage { get; }

    public string? TechnicalDetails { get; }
}
