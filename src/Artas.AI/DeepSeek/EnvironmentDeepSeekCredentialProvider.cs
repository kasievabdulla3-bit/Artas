namespace Artas.AI.DeepSeek;

public sealed class EnvironmentDeepSeekCredentialProvider : IDeepSeekCredentialProvider
{
    public const string EnvironmentVariableName = "ARTAS_DEEPSEEK_API_KEY";
    private readonly string _apiKey;

    public EnvironmentDeepSeekCredentialProvider()
    {
        _apiKey = Environment.GetEnvironmentVariable(EnvironmentVariableName)?.Trim() ?? string.Empty;
        if (_apiKey.Length != 0)
        {
            Environment.SetEnvironmentVariable(EnvironmentVariableName, null);
        }
    }

    public bool TryGetApiKey(out string apiKey)
    {
        apiKey = _apiKey;
        return apiKey.Length != 0;
    }
}
