using System.Runtime.InteropServices;
using Artas.Core.Audio;

namespace Artas.Execution.SystemStatus;

public sealed class WindowsVolumeController : IVolumeController
{
    public bool IsAvailable(out string? unavailableReason)
    {
        if (!OperatingSystem.IsWindows())
        {
            unavailableReason = "Windows Core Audio volume control is available only on Windows.";
            return false;
        }

        try
        {
            using var endpoint = OpenEndpointVolume();
            unavailableReason = endpoint is null ? "The default Windows audio endpoint is unavailable." : null;
            return endpoint is not null;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            unavailableReason = "Windows Core Audio volume control is unavailable: " + ex.Message;
            return false;
        }
    }

    public Task<VolumeSnapshot> GetVolumeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var endpoint = RequireEndpoint();
        endpoint.GetMasterVolumeLevelScalar(out var scalar);
        endpoint.GetMute(out var muted);
        return Task.FromResult(new VolumeSnapshot(ToPercent(scalar), muted, "Windows Core Audio"));
    }

    public async Task<VolumeSnapshot> SetVolumeAsync(int percent, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var clamped = Math.Clamp(percent, 0, 100);
        using var endpoint = RequireEndpoint();
        var eventContext = Guid.Empty;
        endpoint.SetMasterVolumeLevelScalar(clamped / 100f, ref eventContext);
        endpoint.SetMute(clamped == 0, ref eventContext);
        return await GetVolumeAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<VolumeSnapshot> UnmuteAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var endpoint = RequireEndpoint();
        var eventContext = Guid.Empty;
        endpoint.SetMute(false, ref eventContext);
        endpoint.GetMasterVolumeLevelScalar(out var scalar);
        if (scalar <= 0.001f)
        {
            endpoint.SetMasterVolumeLevelScalar(0.30f, ref eventContext);
        }

        return await GetVolumeAsync(cancellationToken).ConfigureAwait(false);
    }

    private static CoreAudioComObject RequireEndpoint() =>
        OpenEndpointVolume() ?? throw new InvalidOperationException("The default Windows audio endpoint is unavailable.");

    private static CoreAudioComObject? OpenEndpointVolume()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        object? enumeratorObject = null;
        IMMDevice? device = null;
        object? endpointObject = null;
        try
        {
            enumeratorObject = new MMDeviceEnumeratorComClass();
            var enumerator = (IMMDeviceEnumerator)enumeratorObject;
            ThrowIfFailed(enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out device));
            var interfaceId = typeof(IAudioEndpointVolumeMembers).GUID;
            ThrowIfFailed(device.Activate(ref interfaceId, 0x17, IntPtr.Zero, out endpointObject));
            return endpointObject is null ? null : new CoreAudioComObject((IAudioEndpointVolumeMembers)endpointObject, endpointObject, device, enumeratorObject);
        }
        catch (COMException)
        {
            Release(endpointObject);
            Release(device);
            Release(enumeratorObject);
            return null;
        }
    }

    private static void Release(object? instance)
    {
        if (OperatingSystem.IsWindows() && instance is not null && Marshal.IsComObject(instance))
        {
            Marshal.FinalReleaseComObject(instance);
        }
    }

    private static void ThrowIfFailed(int result)
    {
        if (result < 0)
        {
            Marshal.ThrowExceptionForHR(result);
        }
    }

    private static int ToPercent(float scalar) => Math.Clamp((int)Math.Round(scalar * 100f, MidpointRounding.AwayFromZero), 0, 100);

    private enum EDataFlow
    {
        Render = 0,
    }

    private enum ERole
    {
        Multimedia = 1,
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private sealed class MMDeviceEnumeratorComClass;

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpointsNotUsed();

        [PreserveSig]
        int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice endpoint);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid interfaceId, int classContext, IntPtr activationParameters, [MarshalAs(UnmanagedType.IUnknown)] out object endpoint);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolumeMembers
    {
        [PreserveSig]
        int RegisterControlChangeNotifyNotUsed();

        [PreserveSig]
        int UnregisterControlChangeNotifyNotUsed();

        [PreserveSig]
        int GetChannelCountNotUsed();

        [PreserveSig]
        int SetMasterVolumeLevelNotUsed();

        [PreserveSig]
        int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);

        [PreserveSig]
        int GetMasterVolumeLevelNotUsed();

        [PreserveSig]
        int GetMasterVolumeLevelScalar(out float level);

        [PreserveSig]
        int SetChannelVolumeLevelNotUsed();

        [PreserveSig]
        int SetChannelVolumeLevelScalarNotUsed();

        [PreserveSig]
        int GetChannelVolumeLevelNotUsed();

        [PreserveSig]
        int GetChannelVolumeLevelScalarNotUsed();

        [PreserveSig]
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid eventContext);

        [PreserveSig]
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }

    private sealed class CoreAudioComObject : IDisposable
    {
        private readonly IAudioEndpointVolumeMembers _endpoint;
        private readonly object _endpointObject;
        private readonly object _deviceObject;
        private readonly object _enumeratorObject;
        private bool _disposed;

        public CoreAudioComObject(IAudioEndpointVolumeMembers endpoint, object endpointObject, object deviceObject, object enumeratorObject)
        {
            _endpoint = endpoint;
            _endpointObject = endpointObject;
            _deviceObject = deviceObject;
            _enumeratorObject = enumeratorObject;
        }

        public void SetMasterVolumeLevelScalar(float level, ref Guid eventContext) => ThrowIfFailed(_endpoint.SetMasterVolumeLevelScalar(level, ref eventContext));

        public void GetMasterVolumeLevelScalar(out float level) => ThrowIfFailed(_endpoint.GetMasterVolumeLevelScalar(out level));

        public void SetMute(bool muted, ref Guid eventContext) => ThrowIfFailed(_endpoint.SetMute(muted, ref eventContext));

        public void GetMute(out bool muted) => ThrowIfFailed(_endpoint.GetMute(out muted));

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Release(_endpointObject);
            Release(_deviceObject);
            Release(_enumeratorObject);
        }

    }
}
