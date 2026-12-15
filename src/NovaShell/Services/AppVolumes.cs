using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using static NovaShell.Services.AudioService;

namespace NovaShell.Services;

/// <summary>Un programma che usa l'audio. Può avere più flussi, anche su uscite diverse: si regolano insieme.</summary>
public sealed class AppSound
{
    internal readonly List<AppVolumes.ISimpleVolume> Streams = [];

    /// <summary>Il file del programma; vuoto per i suoni di Windows.</summary>
    public required string Path { get; init; }
    public required string Name { get; init; }
    public double Level { get; internal set; }
    public bool IsMuted { get; internal set; }

    public void SetLevel(double level)
    {
        Level = Math.Clamp(level, 0, 1);
        if (Level > 0) IsMuted = false; // alzarlo da muto deve far sentire qualcosa
        Apply();
    }

    public void ToggleMute()
    {
        IsMuted = !IsMuted;
        Apply();
    }

    private void Apply()
    {
        var context = Guid.Empty;
        foreach (var stream in Streams) // un errore vuol dire che il flusso si è appena chiuso
        {
            stream.SetMasterVolume((float)Level, ref context);
            stream.SetMute(IsMuted, ref context);
        }
    }
}

/// <summary>Il volume di ogni programma, lo stesso del mixer di Windows: è lui a ricordarlo.</summary>
public static class AppVolumes
{
    // L'ordine dei metodi deve seguire quello delle interfacce COM: quelli non usati sono segnaposto

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionManager
    {
        void GetAudioSessionControl();
        void GetSimpleAudioVolume();
        [PreserveSig] int GetSessionEnumerator(out ISessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionControl
    {
        [PreserveSig] int GetState(out int state);
        void GetDisplayName();
        void SetDisplayName();
        void GetIconPath();
        void SetIconPath();
        void GetGroupingParam();
        void SetGroupingParam();
        void RegisterAudioSessionNotification();
        void UnregisterAudioSessionNotification();
        void GetSessionIdentifier();
        void GetSessionInstanceIdentifier();
        [PreserveSig] int GetProcessId(out uint id);
        [PreserveSig] int IsSystemSoundsSession();
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ISimpleVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid context);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(int access, bool inherit, uint id);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int length);

    private const int Expired = 2;

    private static readonly Dictionary<string, ImageSource?> Icons = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>I programmi con l'audio aperto, anche se in questo momento tacciono. I suoni di Windows per ultimi.</summary>
    public static List<AppSound> Read()
    {
        var found = new Dictionary<string, AppSound>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var enumerator = (IDeviceEnumerator)new DeviceEnumerator();
            if (enumerator.EnumAudioEndpoints(Render, 1, out var devices) != 0 || devices.GetCount(out int count) != 0) return [];
            for (int i = 0; i < count; i++)
                if (devices.Item(i, out var device) == 0) ReadDevice(device, found);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            App.Log("Volume dei programmi non leggibile", ex);
        }
        return found.Values.OrderBy(a => a.Path == "").ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static void ReadDevice(IDevice device, Dictionary<string, AppSound> found)
    {
        var id = typeof(ISessionManager).GUID;
        if (device.Activate(ref id, ClsCtxAll, IntPtr.Zero, out var instance) != 0) return;
        if (((ISessionManager)instance).GetSessionEnumerator(out var sessions) != 0 || sessions.GetCount(out int count) != 0) return;
        for (int i = 0; i < count; i++)
        {
            if (sessions.GetSession(i, out var session) != 0) continue;
            var control = (ISessionControl)session;
            if (control.GetState(out int state) != 0 || state == Expired) continue;

            bool system = control.IsSystemSoundsSession() == 0;
            uint process = 0;
            if (!system && (control.GetProcessId(out process) < 0 || process == 0 || process == Environment.ProcessId)) continue;
            string path = system ? "" : PathOf(process);
            if (!system && path == "") continue; // si è appena chiuso

            var stream = (ISimpleVolume)session;
            if (stream.GetMasterVolume(out float level) != 0 || stream.GetMute(out bool muted) != 0) continue;
            if (!found.TryGetValue(path, out var app))
            {
                string name = system ? Lang.T("Suoni di Windows", "Windows sounds") : NameOf(path, process);
                found[path] = app = new AppSound { Path = path, Name = name, Level = level, IsMuted = muted };
            }
            app.Streams.Add(stream);
            // Se i flussi sono diversi vale il più forte, e quello che si sente
            app.Level = Math.Max(app.Level, level);
            app.IsMuted &= muted;
        }
    }

    /// <summary>Funziona anche con i giochi protetti, di cui non si possono leggere i moduli.</summary>
    private static string PathOf(uint id)
    {
        IntPtr process = OpenProcess(0x1000, false, id); // 0x1000 = solo le informazioni di base
        if (process == IntPtr.Zero) return "";
        var path = new StringBuilder(1024);
        int length = path.Capacity;
        bool read = QueryFullProcessImageName(process, 0, path, ref length);
        CloseHandle(process);
        return read ? path.ToString() : "";
    }

    private static string NameOf(string path, uint id)
    {
        string file = Path.GetFileNameWithoutExtension(path);
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            string description = info.FileDescription?.Trim() ?? "", product = info.ProductName?.Trim() ?? "";
            // A volte la descrizione è solo il nome del file: il prodotto può dire di più
            if (description == "" || (description.Equals(file, StringComparison.OrdinalIgnoreCase) && product != "" && !product.StartsWith(file, StringComparison.OrdinalIgnoreCase)))
                description = product;
            if (description != "") return description;
            using var process = Process.GetProcessById((int)id);
            if (process.MainWindowTitle is { Length: > 0 } title) return title; // molti giochi hanno solo quello
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException)
        {
            // resta il nome del file
        }
        return file;
    }

    public static ImageSource? IconOf(AppSound app)
    {
        if (app.Path == "") return null;
        if (!Icons.TryGetValue(app.Path, out var icon)) Icons[app.Path] = icon = AppCatalog.LoadIcon(app.Path);
        return icon;
    }
}
