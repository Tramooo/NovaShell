using System.Runtime.InteropServices;

namespace NovaShell.Services;

public sealed record AudioOutput(string Id, string Name, bool IsDefault);

/// <summary>Volume dell'uscita audio predefinita (Core Audio di Windows).</summary>
public sealed class AudioService
{
    // L'ordine dei metodi deve seguire quello delle interfacce COM: quelli non usati sono segnaposto

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class DeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int states, out IDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDevice
    {
        [PreserveSig]
        int Activate(ref Guid id, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDeviceCollection
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int Item(int index, out IDevice device);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropertyKey { public Guid Group; public int Id; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropertyValue { public ushort Type, R1, R2, R3; public IntPtr Value, Extra; }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        void GetCount();
        void GetAt();
        [PreserveSig] int GetValue(ref PropertyKey key, out PropertyValue value);
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropertyValue value);

    // Non documentata, ma Windows non offre un altro modo per cambiare uscita
    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    private class PolicyConfig;

    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        void GetMixFormat();
        void GetDeviceFormat();
        void ResetDeviceFormat();
        void SetDeviceFormat();
        void GetProcessingPeriod();
        void SetProcessingPeriod();
        void GetShareMode();
        void SetShareMode();
        void GetPropertyValue();
        void SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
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

    internal const int Render = 0, Multimedia = 1, ClsCtxAll = 23;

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

    /// <summary>Le uscite collegate.</summary>
    public static List<AudioOutput> Outputs()
    {
        var result = new List<AudioOutput>();
        try
        {
            var enumerator = (IDeviceEnumerator)new DeviceEnumerator();
            if (enumerator.EnumAudioEndpoints(Render, 1, out var devices) != 0 || devices.GetCount(out int count) != 0) return result;
            string? current = enumerator.GetDefaultAudioEndpoint(Render, Multimedia, out var device) == 0 && device.GetId(out string chosen) == 0 ? chosen : null;
            for (int i = 0; i < count; i++)
                if (devices.Item(i, out device) == 0 && device.GetId(out string id) == 0) result.Add(new AudioOutput(id, NameOf(device), id == current));
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            App.Log("Uscite audio non leggibili", ex);
        }
        return result;
    }

    private static string NameOf(IDevice device)
    {
        var key = new PropertyKey { Group = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Id = 14 }; // nome completo
        if (device.OpenPropertyStore(0, out var properties) != 0 || properties.GetValue(ref key, out var value) != 0) return "?";
        string? name = value.Type == 31 ? Marshal.PtrToStringUni(value.Value) : null; // 31 = testo
        PropVariantClear(ref value);
        return name ?? "?";
    }

    /// <summary>La rende l'uscita predefinita, anche per le chiamate.</summary>
    public static void Use(string id)
    {
        try
        {
            var policy = (IPolicyConfig)new PolicyConfig();
            for (int role = 0; role < 3; role++)
                if (policy.SetDefaultEndpoint(id, role) is not 0 and var error) App.Log($"Uscita audio non cambiata (errore {error:X})");
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            App.Log("Uscita audio non cambiata", ex);
        }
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
