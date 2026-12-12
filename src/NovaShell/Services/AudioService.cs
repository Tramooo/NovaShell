using System.Runtime.InteropServices;

namespace NovaShell.Services;

/// <summary>Volume dell'uscita audio predefinita (Core Audio di Windows).</summary>
public sealed class AudioService
{
    // L'ordine dei metodi deve seguire quello delle interfacce COM: quelli non usati sono segnaposto

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class DeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    {
        void EnumAudioEndpoints();
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        [PreserveSig]
        int Activate(ref Guid id, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEndpointVolume
    {
        void RegisterControlChangeNotify();
        void UnregisterControlChangeNotify();
        void GetChannelCount();
        void SetMasterVolumeLevel();
        void SetMasterVolumeLevelScalar(float level, ref Guid context);
        void GetMasterVolumeLevel();
        void GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel();
        void SetChannelVolumeLevelScalar();
        void GetChannelVolumeLevel();
        void GetChannelVolumeLevelScalar();
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    private const int Render = 0, Multimedia = 1, ClsCtxAll = 23;

    private IEndpointVolume? _endpoint;

    /// <summary>Si collega all'uscita predefinita attuale: può cambiare, per esempio con le cuffie.</summary>
    public bool Connect()
    {
        _endpoint = null;
        try
        {
            var enumerator = (IDeviceEnumerator)new DeviceEnumerator();
            if (enumerator.GetDefaultAudioEndpoint(Render, Multimedia, out var device) != 0) return false;
            var id = typeof(IEndpointVolume).GUID;
            if (device.Activate(ref id, ClsCtxAll, IntPtr.Zero, out var instance) != 0) return false;
            _endpoint = (IEndpointVolume)instance;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            App.Log("Audio non disponibile", ex);
        }
        return _endpoint != null;
    }

    /// <summary>Null se l'uscita audio non c'è o è stata scollegata.</summary>
    public (double level, bool muted)? Read()
    {
        if (_endpoint == null) return null;
        try
        {
            _endpoint.GetMasterVolumeLevelScalar(out float level);
            _endpoint.GetMute(out bool muted);
            return (level, muted);
        }
        catch (COMException)
        {
            _endpoint = null;
            return null;
        }
    }

    public void SetLevel(double level) => Try((endpoint, context) =>
    {
        endpoint.SetMasterVolumeLevelScalar((float)Math.Clamp(level, 0, 1), ref context);
        // Alzare il volume da muto deve far sentire qualcosa
        if (level > 0) endpoint.SetMute(false, ref context);
    });

    public void SetMuted(bool muted) => Try((endpoint, context) => endpoint.SetMute(muted, ref context));

    private void Try(Action<IEndpointVolume, Guid> action)
    {
        if (_endpoint == null) return;
        try
        {
            action(_endpoint, Guid.Empty);
        }
        catch (COMException)
        {
            _endpoint = null;
        }
    }
}
