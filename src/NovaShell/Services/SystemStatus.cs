using System.Runtime.InteropServices;
using System.Windows.Threading;
using ManagedShell.WindowsTray;
using Windows.Devices.Radios;
using Windows.Networking.Connectivity;

namespace NovaShell.Services;

public enum NetworkKind { None, Cable, WiFi }

/// <summary>Rete, Bluetooth, volume e batteria per la barra. Uno solo per tutti gli schermi.</summary>
public sealed class SystemStatus : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus { public byte OnLine, Flags, Percent, Saver; public int Life, FullLife; }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);

    private readonly AudioService _audio = new();
    private readonly RadioService _radios = new();
    private readonly DispatcherTimer _timer;
    private int _ticks;
    private bool _reading;

    public (NetworkKind kind, int bars, string? name) Network { get; private set; }
    /// <summary>Null se il PC non ce l'ha.</summary>
    public bool? Bluetooth { get; private set; }
    /// <summary>Null se non c'è un'uscita audio.</summary>
    public (double level, bool muted)? Volume { get; private set; }
    /// <summary>Null sui PC senza batteria.</summary>
    public (int percent, bool charging)? Battery { get; private set; }

    /// <summary>Lingua della tastiera; null se ce n'è una sola.</summary>
    public (IntPtr layout, string code, string name)? Keyboard { get; private set; }

    public event Action? Changed;

    public SystemStatus()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Refresh();
    }

    private void Refresh()
    {
        var before = (Network, Bluetooth, Volume, Battery, Keyboard);
        if (_ticks % 10 == 0)
        {
            _audio.Connect(); // l'uscita predefinita può cambiare, per esempio con le cuffie
            Battery = ReadBattery();
            _ = RefreshConnections();
        }
        _ticks++;
        Volume = _audio.Read();
        Keyboard = KeyboardLayouts.Read();
        if (before != (Network, Bluetooth, Volume, Battery, Keyboard)) Changed?.Invoke();
    }

    private async Task RefreshConnections()
    {
        if (_reading) return;
        _reading = true;
        try
        {
            var network = await Task.Run(ReadNetwork);
            await _radios.RefreshAsync();
            var bluetooth = _radios.IsOn(RadioKind.Bluetooth);
            if (network == Network && bluetooth == Bluetooth) return;
            (Network, Bluetooth) = (network, bluetooth);
            Changed?.Invoke();
        }
        finally
        {
            _reading = false;
        }
    }

    private static (NetworkKind, int, string?) ReadNetwork()
    {
        try
        {
            var profile = NetworkInformation.GetInternetConnectionProfile();
            if (profile == null) return (NetworkKind.None, 0, null);
            return profile.IsWlanConnectionProfile
                ? (NetworkKind.WiFi, profile.GetSignalBars() ?? 5, profile.ProfileName)
                : (NetworkKind.Cable, 0, profile.ProfileName);
        }
        catch (Exception)
        {
            return (NetworkKind.None, 0, null); // la rete sta cambiando proprio ora
        }
    }

    private static (int, bool)? ReadBattery() =>
        GetSystemPowerStatus(out var s) && (s.Flags & 128) == 0 && s.Percent <= 100 ? (s.Percent, s.OnLine == 1) : null;

    public void ChangeVolume(double by)
    {
        if (Volume is not var (level, _)) return;
        _audio.SetLevel(level + by);
        Volume = _audio.Read();
        Changed?.Invoke();
    }

    public void SetVolume(double level)
    {
        _audio.SetLevel(level);
        Volume = _audio.Read();
        Changed?.Invoke();
    }

    /// <summary>L'uscita predefinita è appena cambiata.</summary>
    public void ReconnectAudio()
    {
        _audio.Connect();
        Volume = _audio.Read();
        Changed?.Invoke();
    }

    /// <summary>Quanto dura ancora la batteria; null finché Windows non lo sa.</summary>
    public static TimeSpan? BatteryLeft => GetSystemPowerStatus(out var s) && s.Life > 0 ? TimeSpan.FromSeconds(s.Life) : null;

    public void ToggleMute()
    {
        if (Volume is not var (_, muted)) return;
        _audio.SetMuted(!muted);
        Volume = _audio.Read();
        Changed?.Invoke();
    }

    public void Dispose() => _timer.Stop();

    // ---------- Icone nell'area di notifica ----------

    private static readonly string WindowsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";

    private static readonly HashSet<Guid> Replaced = // hanno già un'icona di NovaShell
        new[] { NotificationArea.NETWORK_GUID, NotificationArea.VOLUME_GUID, NotificationArea.POWER_GUID }.Select(Guid.Parse).ToHashSet();

    private static readonly HashSet<Guid> Windows =
        new[]
        {
            NotificationArea.HARDWARE_GUID, NotificationArea.UPDATE_GUID, NotificationArea.MICROPHONE_GUID,
            NotificationArea.LOCATION_GUID, NotificationArea.HEALTH_GUID, NotificationArea.MEETNOW_GUID,
        }.Select(Guid.Parse).ToHashSet();

    private static bool IsFromWindows(NotifyIcon icon) =>
        Windows.Contains(icon.GUID) || icon.Path?.StartsWith(WindowsFolder, StringComparison.OrdinalIgnoreCase) == true;

    // Quella del Bluetooth non ha un GUID, ma in ogni lingua il nome contiene "Bluetooth"
    private static bool IsReplaced(NotifyIcon icon) => Replaced.Contains(icon.GUID)
        || (IsFromWindows(icon) && icon.Title?.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase) == true);

    /// <summary>Icone di Windows, per esempio sicurezza e rimozione sicura dell'hardware.</summary>
    public static bool IsWindowsIcon(NotifyIcon icon) => !icon.IsHidden && !IsReplaced(icon) && IsFromWindows(icon);

    /// <summary>Icone dei programmi aperti in background.</summary>
    public static bool IsAppIcon(NotifyIcon icon) => !icon.IsHidden && !IsReplaced(icon) && !IsFromWindows(icon);
}
