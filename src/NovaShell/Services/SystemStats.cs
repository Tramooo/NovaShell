using System.IO;
using System.Runtime.InteropServices;

namespace NovaShell.Services;

/// <summary>Uso di processore, memoria e disco di sistema.</summary>
public sealed class SystemStats
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, FreePhysical, TotalPage, FreePage, TotalVirtual, FreeVirtual, FreeExtended;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    private long _idle, _total;

    /// <summary>Da 0 a 1, media dall'ultima chiamata.</summary>
    public double Cpu()
    {
        if (!GetSystemTimes(out long idle, out long kernel, out long user)) return 0;
        long total = kernel + user; // il tempo kernel comprende già quello inattivo
        long idleDelta = idle - _idle, totalDelta = total - _total;
        (_idle, _total) = (idle, total);
        return totalDelta > 0 ? Math.Clamp(1 - idleDelta / (double)totalDelta, 0, 1) : 0;
    }

    public static (double used, double total) MemoryBytes()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status)
            ? (status.TotalPhysical - status.FreePhysical, status.TotalPhysical)
            : (0, 1);
    }

    public static (double used, double total) DiskBytes()
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
            return (drive.TotalSize - drive.TotalFreeSpace, drive.TotalSize);
        }
        catch (IOException)
        {
            return (0, 1);
        }
    }
}
