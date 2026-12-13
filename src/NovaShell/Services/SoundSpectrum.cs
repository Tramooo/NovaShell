using System.Runtime.InteropServices;

namespace NovaShell.Services;

/// <summary>
/// Quanto sono forti i suoni bassi, medi e alti che escono dal PC, per le barre della musica.
/// Legge l'uscita audio predefinita (WASAPI loopback): i campioni servono solo per il calcolo e non si conservano.
/// </summary>
public sealed class SoundSpectrum
{
    public const int Bands = 28;

    private const int Size = 2048; // campioni per ogni calcolo: circa 43 ms
    private const double Lowest = 45, Highest = 14000; // Hz
    private const double Range = 34; // dB tra una barra vuota e una piena
    private const double Quietest = -50; // dB: sotto, i fruscii non riempiono le barre

    private const int Loopback = 0x20000, Silent = 2, Float = 3, Extensible = 0xFFFE;
    private static readonly Guid FloatFormat = new("00000003-0000-0010-8000-00AA00389B71");

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, int flags, long buffer, long period, IntPtr format, IntPtr session);
        void GetBufferSize();
        void GetStreamLatency();
        void GetCurrentPadding();
        void IsFormatSupported();
        [PreserveSig] int GetMixFormat(out IntPtr format);
        void GetDevicePeriod();
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        void Reset();
        void SetEventHandle();
        [PreserveSig] int GetService(ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out int frames, out int flags, out long position, out long time);
        [PreserveSig] int ReleaseBuffer(int frames);
        [PreserveSig] int GetNextPacketSize(out int frames);
    }

    private readonly object _lock = new();
    private readonly double[] _levels = new double[Bands];

    // Usati solo dal thread che legge
    private readonly float[] _samples = new float[Size]; // gli ultimi, in cerchio
    private readonly double[] _re = new double[Size], _im = new double[Size];
    private int _next;
    private double _top = Quietest;

    private CancellationTokenSource? _stop;

    /// <summary>Copia i livelli di adesso, da 0 a 1, dai bassi agli acuti.</summary>
    public void Read(double[] levels)
    {
        lock (_lock) _levels.CopyTo(levels, 0);
    }

    public void Start()
    {
        if (_stop != null) return;
        _stop = new CancellationTokenSource();
        var token = _stop.Token;
        new Thread(() => Run(token)) { IsBackground = true, Name = "NovaShell musica" }.Start();
    }

    public void Stop()
    {
        _stop?.Cancel();
        _stop = null;
        lock (_lock) Array.Clear(_levels);
    }

    private void Run(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                Listen(stop);
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException)
            {
                App.Log("Audio in uscita non leggibile", ex);
                return;
            }
            stop.WaitHandle.WaitOne(1000); // nessuna uscita, oppure è cambiata: si riprova
        }
    }

    /// <summary>Segue l'uscita predefinita finché resta quella.</summary>
    private void Listen(CancellationToken stop)
    {
        var enumerator = (AudioService.IDeviceEnumerator)new AudioService.DeviceEnumerator();
        if (DefaultOutput(enumerator) is not var (device, id)) return;

        var clientId = typeof(IAudioClient).GUID;
        if (device.Activate(ref clientId, AudioService.ClsCtxAll, IntPtr.Zero, out var instance) != 0) return;
        var client = (IAudioClient)instance;
        if (client.GetMixFormat(out IntPtr format) != 0) return;
        int channels, rate;
        try
        {
            channels = (ushort)Marshal.ReadInt16(format, 2);
            rate = Marshal.ReadInt32(format, 4);
            if (!IsFloat(format) || client.Initialize(0, Loopback, 2_000_000, 0, format, IntPtr.Zero) != 0) return;
        }
        finally
        {
            Marshal.FreeCoTaskMem(format);
        }
        var captureId = typeof(ICaptureClient).GUID;
        if (client.GetService(ref captureId, out var service) != 0 || client.Start() != 0) return;
        var capture = (ICaptureClient)service;

        long lastSound = Environment.TickCount64, lastCheck = lastSound;
        try
        {
            while (!stop.WaitHandle.WaitOne(16))
            {
                bool heard = false;
                int error;
                int frames;
                while ((error = capture.GetNextPacketSize(out frames)) == 0 && frames > 0)
                {
                    if ((error = capture.GetBuffer(out IntPtr data, out frames, out int flags, out _, out _)) != 0) break;
                    Add(data, frames, channels, (flags & Silent) != 0);
                    capture.ReleaseBuffer(frames);
                    heard = true;
                }
                if (error != 0) return; // uscita scollegata

                long now = Environment.TickCount64;
                if (heard) lastSound = now;
                // Quando nessun programma suona Windows non manda niente, nemmeno il silenzio
                else if (now - lastSound > 80) Array.Clear(_samples);
                Publish(rate, stop);

                if (now - lastCheck < 1000) continue;
                lastCheck = now;
                if (DefaultOutput(enumerator)?.id != id) return; // per esempio sono state collegate le cuffie
            }
        }
        finally
        {
            client.Stop();
            Marshal.FinalReleaseComObject(capture);
            Marshal.FinalReleaseComObject(client);
        }
    }

    private static (AudioService.IDevice device, string id)? DefaultOutput(AudioService.IDeviceEnumerator enumerator) =>
        enumerator.GetDefaultAudioEndpoint(AudioService.Render, AudioService.Multimedia, out var device) == 0 && device.GetId(out string id) == 0
            ? (device, id) : null;

    private static bool IsFloat(IntPtr format)
    {
        int tag = (ushort)Marshal.ReadInt16(format), bits = Marshal.ReadInt16(format, 14);
        return bits == 32 && (tag == Float || tag == Extensible && Marshal.PtrToStructure<Guid>(format + 24) == FloatFormat);
    }

    private unsafe void Add(IntPtr data, int frames, int channels, bool silent)
    {
        var source = (float*)data;
        for (int i = 0; i < frames; i++)
        {
            float sum = 0;
            if (!silent)
                for (int c = 0; c < channels; c++) sum += source[i * channels + c];
            _samples[_next] = sum / Math.Min(channels, 2); // sugli impianti a più canali la musica usa i primi due
            _next = (_next + 1) % Size;
        }
    }

    private void Publish(int rate, CancellationToken stop)
    {
        var levels = new double[Bands];
        Analyze(rate, levels);
        lock (_lock)
            if (!stop.IsCancellationRequested) levels.CopyTo(_levels, 0);
    }

    /// <summary>Divide il suono in fasce, larghe in proporzione alla frequenza come per l'orecchio.</summary>
    private void Analyze(int rate, double[] levels)
    {
        for (int i = 0; i < Size; i++)
        {
            _re[i] = _samples[(_next + i) % Size] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (Size - 1)));
            _im[i] = 0;
        }
        Transform(_re, _im);

        double loudest = double.NegativeInfinity;
        for (int band = 0; band < Bands; band++)
        {
            double from = Lowest * Math.Pow(Highest / Lowest, (double)band / Bands), to = Lowest * Math.Pow(Highest / Lowest, (band + 1.0) / Bands);
            double first = from * Size / rate, last = to * Size / rate, power = 0;
            // Le fasce dei bassi sono più strette di un passo: si prende il valore tra i due vicini
            int steps = Math.Max(1, (int)(last - first));
            for (int s = 0; s < steps; s++)
            {
                double at = first + (last - first) * (s + 0.5) / steps;
                int k = Math.Clamp((int)at, 0, Size / 2 - 2);
                power = Math.Max(power, Power(k) + (Power(k + 1) - Power(k)) * (at - k));
            }
            // Nella musica gli acuti sono molto più deboli dei bassi: si alzano di 3 dB per ottava
            levels[band] = 10 * Math.Log10(power + 1e-12) + 3 * Math.Log2(Math.Sqrt(from * to) / 200);
            loudest = Math.Max(loudest, levels[band]);
        }

        // Il pieno segue il volume del brano: così si muovono anche ascoltando piano
        _top = Math.Max(Math.Max(loudest, _top - 0.08), Quietest);
        for (int band = 0; band < Bands; band++)
            levels[band] = Math.Pow(Math.Clamp((levels[band] - _top + Range) / Range, 0, 1), 1.4);
    }

    private double Power(int k) => (_re[k] * _re[k] + _im[k] * _im[k]) * 16.0 / ((double)Size * Size);

    /// <summary>Trasformata di Fourier veloce, sul posto.</summary>
    private static void Transform(double[] re, double[] im)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (re[i], re[j], im[i], im[j]) = (re[j], re[i], im[j], im[i]);
        }
        for (int length = 2; length <= n; length <<= 1)
        {
            double angle = -2 * Math.PI / length, stepRe = Math.Cos(angle), stepIm = Math.Sin(angle);
            for (int start = 0; start < n; start += length)
            {
                double wRe = 1, wIm = 0;
                for (int k = start; k < start + length / 2; k++)
                {
                    int other = k + length / 2;
                    double r = re[other] * wRe - im[other] * wIm, i = re[other] * wIm + im[other] * wRe;
                    (re[other], im[other]) = (re[k] - r, im[k] - i);
                    (re[k], im[k]) = (re[k] + r, im[k] + i);
                    (wRe, wIm) = (wRe * stepRe - wIm * stepIm, wRe * stepIm + wIm * stepRe);
                }
            }
        }
    }
}
