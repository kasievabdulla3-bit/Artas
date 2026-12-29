namespace Artas.Core.Audio;

public interface IMicrophoneCaptureBackend
{
    string Name { get; }

    string ConfiguredDeviceName { get; }

    bool IsAvailable(out string? unavailableReason);

    IReadOnlyList<AudioInputDeviceInfo> ListInputDevices();

    void SetConfiguredDeviceName(string deviceName);

    Task<IMicrophoneCaptureSession> StartAsync(CancellationToken cancellationToken);
}
