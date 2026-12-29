using Artas.Core.Audio;

namespace Artas.Infrastructure.Audio;

public sealed class PythonVoiceSpeechBackend(VoicePythonRuntime runtime, string engine, string repository, string voice, string engineLabel) : ISpeechSynthesisBackend
{
    public string Name => engineLabel;

    public bool IsAvailable(out string? unavailableReason)
    {
        if (!OperatingSystem.IsWindows())
        {
            unavailableReason = Name + " playback is currently implemented for Windows.";
            return false;
        }

        if (!runtime.IsEngineReady(engine, repository))
        {
            unavailableReason = engineLabel + " runtime/model ещё не установлены.";
            return false;
        }

        unavailableReason = null;
        return true;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task<SpeechSynthesisResult> SpeakAsync(string text, int rate, CancellationToken cancellationToken)
    {
        if (!IsAvailable(out var unavailableReason)) return new SpeechSynthesisResult(SpeechSynthesisStatus.Unavailable, unavailableReason ?? "voice runtime unavailable", Name);
        var output = Path.Combine(Artas.Core.Paths.ArtasPaths.TemporaryDirectory, "artas-voice-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            var speed = Math.Clamp(1.0 + Math.Clamp(rate, -10, 10) * 0.03, 0.75, 1.35);
            await PythonVoiceServer.Get(runtime, engine, repository).SynthesizeAsync(voice, text, speed, output, cancellationToken).ConfigureAwait(false);
            var wav = await File.ReadAllBytesAsync(output, cancellationToken).ConfigureAwait(false);
            if (wav.Length < 1000) return new SpeechSynthesisResult(SpeechSynthesisStatus.Failed, engineLabel + " produced unexpectedly small audio output.", Name);
            cancellationToken.ThrowIfCancellationRequested();
            await VoiceAudioPlayback.PlayWaveAsync(wav, cancellationToken).ConfigureAwait(false);
            return new SpeechSynthesisResult(SpeechSynthesisStatus.Spoken, "Speech was synthesized by local " + engineLabel + " and completed by Windows audio playback.", Name);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new SpeechSynthesisResult(SpeechSynthesisStatus.Cancelled, "Speech synthesis was cancelled.", Name);
        }
        catch (Exception error) when (error is InvalidOperationException or TimeoutException or IOException or NAudio.MmException)
        {
            return new SpeechSynthesisResult(SpeechSynthesisStatus.Failed, error.Message, Name);
        }
        finally
        {
            try { File.Delete(output); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
