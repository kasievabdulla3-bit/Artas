using System.Globalization;
using Artas.Core.Audio;
using NAudio.Wave;

namespace Artas.Infrastructure.Audio;

internal sealed class PiperSpeechBackend : ISpeechSynthesisBackend
{
    private const int MaxCapturedAudioBytes = 8 * 1024 * 1024;

    private readonly string _executablePath;
    private readonly string _modelPath;

    public PiperSpeechBackend(string executablePath, string modelPath)
    {
        _executablePath = (executablePath ?? string.Empty).Trim();
        _modelPath = (modelPath ?? string.Empty).Trim();
    }

    public string Name => "piper-local";

    public bool IsAvailable(out string? unavailableReason)
    {
        if (!ValidateConfiguration(out unavailableReason))
        {
            return false;
        }

        if (!OperatingSystem.IsWindows())
        {
            unavailableReason = "configured Piper speech backend currently supports Windows playback";
            return false;
        }

        unavailableReason = null;
        return true;
    }

    public async Task<SpeechSynthesisResult> SpeakAsync(string text, int rate, CancellationToken cancellationToken)
    {
        if (!ValidateConfiguration(out var unavailableReason))
        {
            return new SpeechSynthesisResult(SpeechSynthesisStatus.Unavailable, unavailableReason ?? "configured Piper speech backend is unavailable", Name);
        }

        if (!OperatingSystem.IsWindows())
        {
            return new SpeechSynthesisResult(SpeechSynthesisStatus.Unavailable, "configured Piper speech backend currently supports Windows playback", Name);
        }

        try
        {
            var lengthScale = Math.Clamp(1.0 - (Math.Clamp(rate, -10, 10) * 0.03), 0.7, 1.3);
            var format = GetVoiceModelFormat(_modelPath);
            byte[] wav;
            var backendDetail = "Piper";
            if (format == PiperVoiceModelFormat.Onnx)
            {
                var synthesisArguments = new[]
                {
                    "-m", _modelPath,
                    "-c", _modelPath + ".json",
                    "-f", "-",
                    "--sentence-silence", "0.1",
                    "--length-scale", lengthScale.ToString("0.00", CultureInfo.InvariantCulture),
                };
                wav = await SpeechProcessRunner.RunForBinaryOutputAsync(_executablePath, synthesisArguments, text + "\n", MaxCapturedAudioBytes, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                backendDetail = UsesCrispAsrRuntime(_executablePath) ? "CrispASR Piper GGUF" : "audio.cpp Piper GGUF";
                wav = await SynthesizeGgufAsync(text, lengthScale, cancellationToken).ConfigureAwait(false);
            }

            if (!IsPlausibleWaveAudio(wav))
            {
                return new SpeechSynthesisResult(SpeechSynthesisStatus.Failed, "configured Piper runtime did not produce valid bounded WAV audio; playback was not started", Name);
            }

            cancellationToken.ThrowIfCancellationRequested();
            await PlayWaveAudioAsync(wav, cancellationToken).ConfigureAwait(false);
            return new SpeechSynthesisResult(SpeechSynthesisStatus.Spoken, "Speech was synthesized locally by the configured " + backendDetail + " runtime and completed by Windows audio playback. Artas cannot independently prove audible playback.", Name);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new SpeechSynthesisResult(SpeechSynthesisStatus.Cancelled, "Speech synthesis was cancelled.", Name);
        }
        catch (Exception error) when (error is InvalidOperationException or TimeoutException or NAudio.MmException)
        {
            return new SpeechSynthesisResult(SpeechSynthesisStatus.Failed, error.Message, Name);
        }
    }

    private bool ValidateConfiguration(out string? unavailableReason)
    {
        unavailableReason = ValidateConfiguredFiles(_executablePath, _modelPath);
        return unavailableReason is null;
    }

    internal static string? ValidateConfiguredFiles(string executablePath, string modelPath)
    {
        if (executablePath.Length == 0 || modelPath.Length == 0)
        {
            return "Piper speech is configured incompletely; both tts_piper_path and tts_piper_model are required";
        }

        if (executablePath.Length > 500 || modelPath.Length > 500 || executablePath.Any(char.IsControl) || modelPath.Any(char.IsControl))
        {
            return "Piper executable/model paths must be bounded to 500 characters and contain no control characters";
        }

        if (!Path.IsPathFullyQualified(executablePath) || !Path.IsPathFullyQualified(modelPath))
        {
            return "Piper executable and model paths must be absolute";
        }

        if (!IsUsableFile(executablePath))
        {
            return "configured Piper executable is missing or is a directory";
        }

        return ValidateVoiceModelFiles(modelPath);
    }

    internal static string? ValidateVoiceModelFiles(string modelPath)
    {
        if (modelPath.Length == 0 || modelPath.Length > 500 || modelPath.Any(char.IsControl) || !Path.IsPathFullyQualified(modelPath))
        {
            return "Piper voice model path must be one bounded absolute path without control characters";
        }

        if (!IsUsableFile(modelPath) || new FileInfo(modelPath).Length is <= 0 or > 512 * 1024 * 1024)
        {
            return "configured Piper voice model is missing, empty, is a directory, or exceeds the bounded 512 MiB validation limit";
        }

        var format = GetVoiceModelFormat(modelPath);
        if (format == PiperVoiceModelFormat.Unsupported)
        {
            return "Piper voice model must be an ONNX voice (.onnx with its .onnx.json sidecar) or a Piper GGUF voice (.gguf)";
        }

        if (format == PiperVoiceModelFormat.Onnx && !IsUsableFile(modelPath + ".json"))
        {
            return "configured Piper ONNX voice model config (.onnx.json) is missing or is a directory beside the model";
        }

        if (format == PiperVoiceModelFormat.Gguf && !HasGgufMagic(modelPath))
        {
            return "configured Piper GGUF voice does not start with the GGUF binary magic header";
        }

        return null;
    }

    internal enum PiperVoiceModelFormat
    {
        Unsupported,
        Onnx,
        Gguf,
    }

    internal static PiperVoiceModelFormat GetVoiceModelFormat(string modelPath)
    {
        var extension = Path.GetExtension(modelPath);
        return extension.Equals(".onnx", StringComparison.OrdinalIgnoreCase)
            ? PiperVoiceModelFormat.Onnx
            : extension.Equals(".gguf", StringComparison.OrdinalIgnoreCase)
                ? PiperVoiceModelFormat.Gguf
                : PiperVoiceModelFormat.Unsupported;
    }

    private static bool HasGgufMagic(string modelPath)
    {
        try
        {
            using var stream = new FileStream(modelPath, FileMode.Open, FileAccess.Read, FileShare.Read, 8, FileOptions.SequentialScan);
            Span<byte> magic = stackalloc byte[4];
            return stream.Read(magic) == magic.Length
                && magic[0] == (byte)'G'
                && magic[1] == (byte)'G'
                && magic[2] == (byte)'U'
                && magic[3] == (byte)'F';
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private async Task<byte[]> SynthesizeGgufAsync(string text, double lengthScale, CancellationToken cancellationToken)
    {
        var outputPath = Path.Combine(Artas.Core.Paths.ArtasPaths.TemporaryDirectory, "artas-piper-gguf-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            var arguments = BuildGgufArguments(_executablePath, _modelPath, outputPath, text, lengthScale);
            await SpeechProcessRunner.RunAsync(_executablePath, arguments, null, cancellationToken).ConfigureAwait(false);
            var output = new FileInfo(outputPath);
            if (!output.Exists || output.Length == 0)
            {
                throw new InvalidOperationException("Piper GGUF runtime completed without writing the requested WAV output file.");
            }

            if (output.Length > MaxCapturedAudioBytes)
            {
                throw new InvalidOperationException("Piper GGUF runtime produced more audio data than the bounded memory limit.");
            }

            return await File.ReadAllBytesAsync(outputPath, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (File.Exists(outputPath))
                {
                    File.Delete(outputPath);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    internal static IReadOnlyList<string> BuildGgufArguments(string executablePath, string modelPath, string outputPath, string text, double lengthScale)
    {
        if (UsesCrispAsrRuntime(executablePath))
        {
            return ["--backend", "piper", "-m", modelPath, "--tts", text, "--tts-output", outputPath];
        }

        var speed = Math.Clamp(1.0 / lengthScale, 0.5, 2.0).ToString("0.00", CultureInfo.InvariantCulture);
        return ["--task", "tts", "--family", "piper_tts", "--model", modelPath, "--backend", "cpu", "--text", text, "--out", outputPath, "--request-option", "speed=" + speed];
    }

    private static bool UsesCrispAsrRuntime(string executablePath) =>
        Path.GetFileNameWithoutExtension(executablePath).Contains("crispasr", StringComparison.OrdinalIgnoreCase);

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static async Task PlayWaveAudioAsync(byte[] wav, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(wav, writable: false);
        using var reader = new WaveFileReader(stream);
        using var output = new WaveOut();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        output.PlaybackStopped += (_, args) =>
        {
            if (args.Exception is not null)
            {
                completion.TrySetException(args.Exception);
            }
            else
            {
                completion.TrySetResult();
            }
        };
        output.Init(reader);
        output.Play();
        using var registration = cancellationToken.Register(() =>
        {
            completion.TrySetCanceled(cancellationToken);
            try
            {
                output.Stop();
            }
            catch (NAudio.MmException)
            {
            }
        });
        await completion.Task.ConfigureAwait(false);
    }

    private static bool IsUsableFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            info.Refresh();
            return info.Exists && (info.Attributes & FileAttributes.Directory) == 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool IsPlausibleWaveAudio(byte[] audio) =>
        audio.Length >= 64
        && audio[0] == (byte)'R'
        && audio[1] == (byte)'I'
        && audio[2] == (byte)'F'
        && audio[3] == (byte)'F'
        && audio[8] == (byte)'W'
        && audio[9] == (byte)'A'
        && audio[10] == (byte)'V'
        && audio[11] == (byte)'E';
}
