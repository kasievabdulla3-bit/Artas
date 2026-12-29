namespace Artas.Core.Audio;

public interface IVoiceInputService : IDisposable
{
    event EventHandler? StateChanged;

    event EventHandler? AutoStopRequested;

    VoiceInputPhase Phase { get; }

    bool IsEnabled { get; }

    bool AutoStopEnabled { get; }

    bool HasVoiceActivity { get; }

    double InputLevel { get; }

    string ConfiguredInputDeviceName { get; }

    void SetEnabled(bool enabled);

    void SetAutoStopEnabled(bool enabled);

    VoiceInputCapability GetCapability();

    IReadOnlyList<AudioInputDeviceInfo> ListInputDevices();

    bool TrySetInputDevice(string deviceName, out string? errorMessage);

    Task<VoiceInputStartResult> StartCaptureAsync(CancellationToken cancellationToken = default);

    Task<VoiceInputResult> StopAndTranscribeAsync(CancellationToken cancellationToken = default);

    void Cancel();
}
