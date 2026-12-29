namespace Artas.AI.DeepSeek;

public interface IDeepSeekCredentialProvider
{
    bool TryGetApiKey(out string apiKey);
}
