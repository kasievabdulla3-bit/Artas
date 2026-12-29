using Artas.Core.Audio;

namespace Artas.Infrastructure.Audio;

public sealed class UnsupportedMicrophoneCaptureBackend(string platformDescription) : IMicrophoneCaptureBackend
{
    public string Name => "unsupported";

    public string ConfiguredDeviceName => string.Empty;

    public void SetConfiguredDeviceName(string deviceName)
    {
    }

    public bool IsAvailable(out string? unavailableReason)
    {
        unavailableReason = "голосовой ввод пока не поддерживается на " + platformDescription + "; supported target: Windows WaveIn";
        return false;
    }

    public IReadOnlyList<AudioInputDeviceInfo> ListInputDevices() => [];

    public Task<IMicrophoneCaptureSession> StartAsync(CancellationToken cancellationToken) =>
        throw new InvalidOperationException("microphone capture is unsupported on this platform");
}
