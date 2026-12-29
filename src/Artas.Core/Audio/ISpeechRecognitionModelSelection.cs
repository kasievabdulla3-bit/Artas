namespace Artas.Core.Audio;

public interface ISpeechRecognitionModelSelection
{
    event EventHandler? SelectionChanged;

    string RequestedModelKey { get; }

    string EffectiveModelKey { get; }

    bool TrySetModel(string key, out string? errorMessage);
}
