using Artas.Core.Audio;
using System.Runtime.Versioning;
using NAudio.Wave;

namespace Artas.Infrastructure.Audio;

[SupportedOSPlatform("windows")]
internal sealed class WindowsWaveInCaptureSession : IMicrophoneCaptureSession
{
    public const int SampleRate = 16000;
    private const int LevelFrameSamples = SampleRate / 20;
    private const int BytesPerSample = 2;
    private static readonly int MaxAudioBytes = (int)(SampleRate * BytesPerSample * VoiceEndpointDetector.MaxCaptureSeconds);
    private readonly WaveIn _waveIn;
    private readonly MemoryStream _audio = new(1024 * 1024);
    private readonly object _sync = new();
    private readonly TaskCompletionSource<Exception?> _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _truncated;
    private bool _cancelled;
    private bool _disposed;
    private long _bytesCaptured;
    private Task<CapturedAudio>? _stopTask;

    public WindowsWaveInCaptureSession(WaveIn waveIn)
    {
        _waveIn = waveIn ?? throw new ArgumentNullException(nameof(waveIn));
        _waveIn.DataAvailable += OnDataAvailable;
        _waveIn.RecordingStopped += OnRecordingStopped;
    }

    public event EventHandler<VoiceInputLevelEventArgs>? LevelChanged;

    public TimeSpan Duration => TimeSpan.FromSeconds(Interlocked.Read(ref _bytesCaptured) / (double)(SampleRate * BytesPerSample));

    public Task<CapturedAudio> StopAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            _stopTask ??= StopCoreAsync(cancellationToken);
            return _stopTask;
        }
    }

    public void Cancel()
    {
        lock (_sync)
        {
            _cancelled = true;
        }

        try
        {
            _waveIn.StopRecording();
        }
        catch (Exception ex) when (ex is InvalidOperationException or NAudio.MmException)
        {
            _stopped.TrySetResult(ex);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Cancel();
        _waveIn.DataAvailable -= OnDataAvailable;
        _waveIn.RecordingStopped -= OnRecordingStopped;
        _waveIn.Dispose();
        _audio.Dispose();
    }

    private async Task<CapturedAudio> StopCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            _waveIn.StopRecording();
        }
        catch (Exception ex) when (ex is InvalidOperationException or NAudio.MmException)
        {
            _stopped.TrySetResult(ex);
        }

        Exception? stopError;
        using (cancellationToken.Register(() => _stopped.TrySetCanceled(cancellationToken)))
        {
            stopError = await _stopped.Task.ConfigureAwait(false);
        }

        byte[] bytes;
        bool truncated;
        bool cancelled;
        lock (_sync)
        {
            bytes = _audio.ToArray();
            truncated = _truncated;
            cancelled = _cancelled;
        }

        if (cancelled)
        {
            return new CapturedAudio([], SampleRate, truncated, "запись отменена");
        }

        var samples = new float[bytes.Length / BytesPerSample];
        for (var index = 0; index < samples.Length; index++)
        {
            var pcm = BitConverter.ToInt16(bytes, index * BytesPerSample);
            samples[index] = pcm / 32768f;
        }

        return new CapturedAudio(samples, SampleRate, truncated, stopError?.Message);
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs args)
    {
        if (args.BytesRecorded <= 0)
        {
            return;
        }

        var accepted = args.BytesRecorded;
        lock (_sync)
        {
            if (_bytesCaptured + args.BytesRecorded > MaxAudioBytes)
            {
                accepted = (int)Math.Max(0, MaxAudioBytes - _bytesCaptured);
                _truncated = true;
            }

            if (accepted > 0)
            {
                _audio.Write(args.Buffer, 0, accepted);
                _bytesCaptured += accepted;
            }
        }

        PublishLevel(args.Buffer.AsSpan(0, accepted));
        if (accepted < args.BytesRecorded)
        {
            try
            {
                _waveIn.StopRecording();
            }
            catch (Exception ex) when (ex is InvalidOperationException or NAudio.MmException)
            {
            }
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs args) => _stopped.TrySetResult(args.Exception);

    private void PublishLevel(ReadOnlySpan<byte> pcm)
    {
        var frameBytes = LevelFrameSamples * BytesPerSample;
        for (var offset = 0; offset < pcm.Length; offset += frameBytes)
        {
            var frame = pcm.Slice(offset, Math.Min(frameBytes, pcm.Length - offset));
            var count = frame.Length / BytesPerSample;
            if (count == 0)
            {
                continue;
            }

            double sumSquares = 0;
            for (var index = 0; index < count; index++)
            {
                var sample = BitConverter.ToInt16(frame.Slice(index * BytesPerSample, BytesPerSample)) / 32768f;
                sumSquares += sample * sample;
            }

            var rms = Math.Sqrt(sumSquares / count);
            LevelChanged?.Invoke(this, new VoiceInputLevelEventArgs(rms, Math.Min(1.0, rms * 9.0)));
        }
    }
}
