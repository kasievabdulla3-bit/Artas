namespace Artas.Core.Audio;

public interface ITextToSpeechService : IDisposable
{
    bool IsEnabled { get; }

    bool HasPendingOrActiveSpeech { get; }

    int DefaultRate { get; }

    void SetEnabled(bool enabled);

    void SetDefaultRate(int rate);

    SpeechCapability GetCapability();

    Task<SpeechSynthesisResult> SpeakAsync(string text, int? rate = null, CancellationToken cancellationToken = default);

    void Interrupt();
}
