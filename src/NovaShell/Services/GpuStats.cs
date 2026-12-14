using System.Runtime.InteropServices;

namespace NovaShell.Services;

/// <summary>Uso e temperatura della scheda video, chiesti a Windows e al driver.</summary>
public sealed class GpuStats : IDisposable
{
    private const uint AsDouble = 0x200;
    private const int MoreData = unchecked((int)0x800007D2);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQueryW(string? source, IntPtr data, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounterW(IntPtr query, string path, IntPtr data, out IntPtr counter);
    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")]
    private static extern int PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);
    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(IntPtr query);

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterInfo { public uint Handle, LuidLow; public int LuidHigh; public uint Sources; public int Precise; }

    [StructLayout(LayoutKind.Sequential)]
    private struct EnumAdapters { public uint Count; public IntPtr Adapters; }

    [StructLayout(LayoutKind.Sequential)]
    private struct QueryInfo { public uint Adapter; public int Type; public IntPtr Data; public uint Size; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PerfData
    {
        public uint Index;
        public ulong Memory, MaxMemory, MaxMemoryOc, MemoryBandwidth, PcieBandwidth;
        public uint Fan, Power, Temperature; // la temperatura è in decimi di grado
        public byte PowerState;
    }

    [DllImport("gdi32.dll")] private static extern int D3DKMTEnumAdapters2(ref EnumAdapters data);
    [DllImport("gdi32.dll")] private static extern int D3DKMTQueryAdapterInfo(ref QueryInfo data);
    [DllImport("gdi32.dll")] private static extern int D3DKMTCloseAdapter(ref uint adapter);

    private readonly IntPtr _query, _counter;
    private readonly List<uint> _adapters = new();

    public GpuStats()
    {
        if (PdhOpenQueryW(null, IntPtr.Zero, out _query) == 0
            && PdhAddEnglishCounterW(_query, @"\GPU Engine(*engtype_3D)\Utilization Percentage", IntPtr.Zero, out _counter) == 0)
            PdhCollectQueryData(_query); // la prima lettura fa solo da riferimento

        var list = new EnumAdapters();
        if (D3DKMTEnumAdapters2(ref list) != 0 || list.Count == 0) return;
        int size = Marshal.SizeOf<AdapterInfo>();
        list.Adapters = Marshal.AllocHGlobal(size * (int)list.Count);
        try
        {
            if (D3DKMTEnumAdapters2(ref list) != 0) return;
            for (int i = 0; i < list.Count; i++) _adapters.Add(Marshal.PtrToStructure<AdapterInfo>(list.Adapters + i * size).Handle);
        }
        finally
        {
            Marshal.FreeHGlobal(list.Adapters);
        }
    }

    /// <summary>Da 0 a 1 per la scheda più impegnata, o null se Windows non lo dice.</summary>
    public double? Usage()
    {
        if (_counter == IntPtr.Zero || PdhCollectQueryData(_query) != 0) return null;
        uint size = 0;
        if (PdhGetFormattedCounterArrayW(_counter, AsDouble, ref size, out _, IntPtr.Zero) != MoreData) return null;
        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(_counter, AsDouble, ref size, out uint count, buffer) != 0) return null;
            // Una voce per programma e per scheda, come "pid_12_luid_0x0_0xD0F1_phys_0_eng_0_engtype_3D": si sommano quelle della stessa scheda
            var cards = new Dictionary<string, double>();
            for (int i = 0; i < count; i++)
            {
                IntPtr item = buffer + i * 24; // nome, stato, valore
                if (Marshal.ReadInt32(item, 8) != 0) continue;
                string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "";
                int start = name.IndexOf("luid_", StringComparison.Ordinal), end = name.IndexOf("_eng_", StringComparison.Ordinal);
                if (start < 0 || end < start) continue;
                string card = name[start..end];
                cards[card] = cards.GetValueOrDefault(card) + BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, 16));
            }
            return cards.Count == 0 ? null : Math.Clamp(cards.Values.Max() / 100, 0, 1);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Gradi della scheda più calda, o null se il driver non lo dice.</summary>
    public double? Temperature()
    {
        double? hottest = null;
        int size = Marshal.SizeOf<PerfData>();
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            foreach (uint adapter in _adapters)
            {
                Marshal.Copy(new byte[size], 0, buffer, size);
                var query = new QueryInfo { Adapter = adapter, Type = 62, Data = buffer, Size = (uint)size };
                if (D3DKMTQueryAdapterInfo(ref query) != 0) continue;
                double degrees = Marshal.PtrToStructure<PerfData>(buffer).Temperature / 10.0;
                if (degrees is > 1 and < 150 && !(hottest >= degrees)) hottest = degrees;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        return hottest;
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero) PdhCloseQuery(_query);
        foreach (uint adapter in _adapters)
        {
            uint handle = adapter;
            D3DKMTCloseAdapter(ref handle);
        }
        _adapters.Clear();
    }
}
