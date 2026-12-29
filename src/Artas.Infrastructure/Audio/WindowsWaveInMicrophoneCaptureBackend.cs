using Artas.Core.Audio;
using System.Runtime.Versioning;
using NAudio.Wave;

namespace Artas.Infrastructure.Audio;

[SupportedOSPlatform("windows")]
public sealed class WindowsWaveInMicrophoneCaptureBackend : IMicrophoneCaptureBackend
{
    private volatile string _configuredDeviceName;

    public WindowsWaveInMicrophoneCaptureBackend(string configuredDeviceName = "")
    {
        _configuredDeviceName = configuredDeviceName.Trim();
    }

    public string Name => "Windows WaveIn";

    public string ConfiguredDeviceName => _configuredDeviceName;

    public void SetConfiguredDeviceName(string deviceName) => _configuredDeviceName = (deviceName ?? string.Empty).Trim();

    public bool IsAvailable(out string? unavailableReason)
    {
        if (!OperatingSystem.IsWindows())
        {
            unavailableReason = "Windows WaveIn capture backend поддерживается только на Windows";
            return false;
        }

        try
        {
            var devices = ListInputDevices();
            if (devices.Count == 0)
            {
                unavailableReason = "Windows не сообщает ни одного microphone input device";
                return false;
            }

            if (!string.IsNullOrWhiteSpace(_configuredDeviceName))
            {
                var matches = devices.Count(device => string.Equals(device.Name, _configuredDeviceName, StringComparison.Ordinal));
                if (matches == 0)
                {
                    unavailableReason = "выбранный микрофон не найден среди текущих Windows input devices; WaveIn может показывать укороченное имя устройства";
                    return false;
                }

                if (matches != 1)
                {
                    unavailableReason = "несколько Windows input devices имеют одинаковое имя; WaveIn не позволяет выбрать однозначно";
                    return false;
                }
            }

            unavailableReason = null;
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NAudio.MmException or ArgumentException or UnauthorizedAccessException)
        {
            unavailableReason = "не удалось проверить Windows microphone devices: " + ex.Message;
            return false;
        }
    }

    public IReadOnlyList<AudioInputDeviceInfo> ListInputDevices()
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        var devices = new List<AudioInputDeviceInfo>();
        for (var index = 0; index < WaveIn.DeviceCount; index++)
        {
            var capabilities = WaveIn.GetCapabilities(index);
            devices.Add(new AudioInputDeviceInfo(capabilities.ProductName, false, false));
        }

        return devices;
    }

    public Task<IMicrophoneCaptureSession> StartAsync(CancellationToken cancellationToken)
    {
        if (!IsAvailable(out var unavailableReason))
        {
            throw new InvalidOperationException(unavailableReason ?? "Windows capture is unavailable");
        }

        var deviceNumber = -1;
        if (!string.IsNullOrWhiteSpace(_configuredDeviceName))
        {
            var matches = new List<int>();
            for (var index = 0; index < WaveIn.DeviceCount; index++)
            {
                if (string.Equals(WaveIn.GetCapabilities(index).ProductName, _configuredDeviceName, StringComparison.Ordinal))
                {
                    matches.Add(index);
                }
            }

            if (matches.Count != 1)
            {
                throw new InvalidOperationException("configured Windows microphone is missing or ambiguous");
            }

            deviceNumber = matches[0];
        }

        var waveIn = new WaveIn
        {
            DeviceNumber = deviceNumber,
            WaveFormat = new WaveFormat(16000, 16, 1),
            BufferMilliseconds = 30,
            NumberOfBuffers = 3,
        };
        var session = new WindowsWaveInCaptureSession(waveIn);
        try
        {
            waveIn.StartRecording();
            return Task.FromResult<IMicrophoneCaptureSession>(session);
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }
}
