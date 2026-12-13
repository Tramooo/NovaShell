using System.Management;
using System.Runtime.InteropServices;

namespace NovaShell.Services;

/// <summary>
/// Luminosità di uno schermo: via WMI per i portatili, via DDC/CI per i monitor esterni.
/// Sono chiamate lente (decine di millisecondi): vanno fatte fuori dal thread dell'interfaccia.
/// </summary>
/// <param name="monitor">Schermo da regolare.</param>
/// <param name="primary">WMI non dice quale schermo regola: vale solo per il principale.</param>
public sealed class BrightnessService(IntPtr monitor, bool primary)
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PhysicalMonitor
    {
        public IntPtr Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    }

    [DllImport("dxva2.dll")]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);

    [DllImport("dxva2.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] PhysicalMonitor[] monitors);

    [DllImport("dxva2.dll")]
    private static extern bool DestroyPhysicalMonitors(uint count, PhysicalMonitor[] monitors);

    [DllImport("dxva2.dll")]
    private static extern bool GetMonitorBrightness(IntPtr monitor, out uint min, out uint current, out uint max);

    [DllImport("dxva2.dll")]
    private static extern bool SetMonitorBrightness(IntPtr monitor, uint value);

    private readonly object _access = new();
    private double? _pending;
    private bool _writing;

    /// <summary>Da 0 a 1, oppure null se lo schermo non permette di regolarla.</summary>
    public Task<double?> ReadAsync() => Task.Run(() =>
    {
        lock (_access) return (primary ? ReadPanel() : null) ?? WithMonitor((_, min, current, max) => (current - min) / (double)(max - min));
    });

    /// <summary>Durante un trascinamento arrivano molti valori: scrive solo il più recente.</summary>
    public void Set(double level)
    {
        lock (this)
        {
            _pending = Math.Clamp(level, 0, 1);
            if (_writing) return;
            _writing = true;
        }
        Task.Run(() =>
        {
            while (true)
            {
                double value;
                lock (this)
                {
                    if (_pending is not { } next)
                    {
                        _writing = false;
                        return;
                    }
                    value = next;
                    _pending = null;
                }
                lock (_access)
                {
                    if (!primary || !WritePanel(value))
                        WithMonitor((handle, min, _, max) => SetMonitorBrightness(handle, (uint)Math.Round(min + value * (max - min))) ? 1 : 0);
                }
            }
        });
    }

    private static double? ReadPanel()
    {
        try
        {
            using var search = new ManagementObjectSearcher(@"root\wmi", "SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active = TRUE");
            foreach (var item in search.Get()) return Convert.ToInt32(item["CurrentBrightness"]) / 100.0;
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
            // normale sui PC fissi: lo schermo non è gestito da WMI
        }
        return null;
    }

    private static bool WritePanel(double level)
    {
        try
        {
            using var search = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active = TRUE");
            foreach (ManagementObject item in search.Get())
            {
                item.InvokeMethod("WmiSetBrightness", [0u, (byte)Math.Round(level * 100)]);
                return true;
            }
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
        }
        return false;
    }

    private double? WithMonitor(Func<IntPtr, uint, uint, uint, double> action)
    {
        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out uint count) || count == 0) return null;
        var monitors = new PhysicalMonitor[count];
        if (!GetPhysicalMonitorsFromHMONITOR(monitor, count, monitors)) return null;
        try
        {
            IntPtr handle = monitors[0].Handle;
            return GetMonitorBrightness(handle, out uint min, out uint current, out uint max) && max > min
                ? action(handle, min, current, max)
                : null;
        }
        finally
        {
            DestroyPhysicalMonitors(count, monitors);
        }
    }
}
