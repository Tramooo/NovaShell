using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace NovaShell.Services;

/// <summary>
/// Conta i fotogrammi di un programma ascoltando gli eventi che Windows registra a ogni immagine consegnata allo schermo (ETW),
/// come fa PresentMon. Nel gioco non entra niente.
/// </summary>
public sealed class FrameCounter : IDisposable
{
    private const string SessionName = "NovaShell-FPS";

    // Chi scrive gli eventi: DirectX 10-12, DirectX 9 e, per tutto il resto (Vulkan, OpenGL), il nucleo grafico di Windows
    private static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3D9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private static readonly Guid Kernel = new("802EC45A-1E99-4B83-9920-87C98277BA9D");
    private const ulong KernelPresent = 0x8000000;

    private const int AlreadyExists = 183;
    private const ulong InvalidTrace = ulong.MaxValue;
    private const int PropertiesSize = 120, BufferSize = PropertiesSize + 1024, LogFileSize = 448; // misure di Windows a 64 bit

    private delegate void EventCallback(IntPtr record);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int StartTraceW(out ulong session, string name, IntPtr properties);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int ControlTraceW(ulong session, string? name, IntPtr properties, uint code);
    [DllImport("advapi32.dll")]
    private static extern int EnableTraceEx2(ulong session, in Guid provider, uint code, byte level, ulong any, ulong all, uint timeout, IntPtr parameters);
    [DllImport("advapi32.dll")]
    private static extern ulong OpenTraceW(IntPtr logFile);
    [DllImport("advapi32.dll")]
    private static extern int ProcessTrace(ulong[] traces, uint count, IntPtr start, IntPtr end);
    [DllImport("advapi32.dll")]
    private static extern int CloseTrace(ulong trace);

    private readonly int _process;
    private readonly EventCallback _callback; // tenuto in vita finché Windows lo chiama
    // Istanti dei fotogrammi: Windows consegna gli eventi a blocchi, contare quelli arrivati in un secondo darebbe numeri a caso
    private readonly Queue<long> _directX = new(), _kernel = new();
    private ulong _session, _trace = InvalidTrace;
    private Thread? _reader;
    private int _empty;

    /// <summary>L'account può leggere questi eventi: serve il gruppo "Performance Log Users", o essere amministratore.</summary>
    public static bool IsAllowed
    {
        get
        {
            using var user = WindowsIdentity.GetCurrent();
            var roles = new WindowsPrincipal(user);
            return roles.IsInRole(WindowsBuiltInRole.Administrator) || roles.IsInRole(new SecurityIdentifier("S-1-5-32-559"));
        }
    }

    public FrameCounter(int process)
    {
        _process = process;
        _callback = OnEvent;
        if (!IsAllowed) return;

        int error = WithProperties(p => StartTraceW(out _session, SessionName, p));
        if (error == AlreadyExists)
        {
            // Rimasta da una volta in cui NovaShell si è interrotta
            WithProperties(p => ControlTraceW(0, SessionName, p, 1));
            error = WithProperties(p => StartTraceW(out _session, SessionName, p));
        }
        if (error != 0)
        {
            _session = 0;
            App.Log($"FPS non disponibili: errore {error}");
            return;
        }
        Enable(Dxgi, ulong.MaxValue);
        Enable(D3D9, ulong.MaxValue);
        Listen();
    }

    private void Enable(in Guid provider, ulong keywords) => EnableTraceEx2(_session, provider, 1, 4, keywords, 0, 0, IntPtr.Zero);

    private static int WithProperties(Func<IntPtr, int> call)
    {
        IntPtr p = Marshal.AllocHGlobal(BufferSize);
        try
        {
            Marshal.Copy(new byte[BufferSize], 0, p, BufferSize);
            Marshal.WriteInt32(p, 0, BufferSize);
            Marshal.WriteInt32(p, 40, 1);               // istanti come Stopwatch
            Marshal.WriteInt32(p, 44, 0x20000);         // WNODE_FLAG_TRACED_GUID
            Marshal.WriteInt32(p, 64, 0x100);           // in diretta, senza file
            Marshal.WriteInt32(p, 68, 1);               // consegna ogni secondo
            Marshal.WriteInt32(p, 116, PropertiesSize); // dove va il nome
            return call(p);
        }
        finally
        {
            Marshal.FreeHGlobal(p);
        }
    }

    private void Listen()
    {
        IntPtr file = Marshal.AllocHGlobal(LogFileSize), name = Marshal.StringToHGlobalUni(SessionName);
        try
        {
            Marshal.Copy(new byte[LogFileSize], 0, file, LogFileSize);
            Marshal.WriteIntPtr(file, 8, name);
            Marshal.WriteInt32(file, 28, 0x10000100); // in diretta, nel formato nuovo
            Marshal.WriteIntPtr(file, 424, Marshal.GetFunctionPointerForDelegate(_callback));
            _trace = OpenTraceW(file);
        }
        finally
        {
            Marshal.FreeHGlobal(file);
            Marshal.FreeHGlobal(name);
        }
        if (_trace == InvalidTrace)
        {
            App.Log("FPS non disponibili: gli eventi non si leggono");
            return;
        }
        ulong trace = _trace;
        _reader = new Thread(() => ProcessTrace([trace], 1, IntPtr.Zero, IntPtr.Zero)) { IsBackground = true, Name = "FPS" };
        _reader.Start(); // torna quando la sessione si ferma
    }

    /// <summary>Chiamata da Windows per ogni evento di ogni programma.</summary>
    private void OnEvent(IntPtr record)
    {
        // Intestazione dell'evento: processo a 12, istante a 16, autore a 24, tipo a 40
        if (Marshal.ReadInt32(record, 12) != _process) return;
        uint provider = (uint)Marshal.ReadInt32(record, 24);
        int id = Marshal.ReadInt16(record, 40);
        var frames = provider switch
        {
            0xCA11C036 when id is 42 or 55 => _directX,
            0x783ACA0A when id == 1 => _directX,
            0x802EC45A when id == 184 => _kernel,
            _ => null,
        };
        if (frames == null) return;
        long time = Marshal.ReadInt64(record, 16);
        lock (_directX)
        {
            frames.Enqueue(time);
            while (time - frames.Peek() > Stopwatch.Frequency) frames.Dequeue();
        }
    }

    /// <summary>Fotogrammi al secondo, misurati sull'ultimo secondo ricevuto. Null se non si sanno.</summary>
    public double? Read(long now)
    {
        if (_trace == InvalidTrace) return null;
        lock (_directX)
        {
            if (Rate(_directX, now) is { } rate) return rate;
            // Il nucleo grafico racconta di tutti i programmi: si ascolta solo se il gioco non usa DirectX
            if (++_empty == 4) Enable(Kernel, KernelPresent);
            return Rate(_kernel, now);
        }
    }

    private static double? Rate(Queue<long> frames, long now)
    {
        if (frames.Count < 2) return null;
        long last = frames.Last();
        if (now - last > 3 * Stopwatch.Frequency) return null; // non disegna più
        return (frames.Count - 1) * (double)Stopwatch.Frequency / Math.Max(1, last - frames.Peek());
    }

    public void Dispose()
    {
        if (_session == 0) return;
        WithProperties(p => ControlTraceW(_session, null, p, 1));
        _session = 0;
        if (_trace != InvalidTrace) CloseTrace(_trace);
        _trace = InvalidTrace;
        _reader?.Join(3000);
    }
}
