using System.Diagnostics;
using System.Net.NetworkInformation;

namespace NovaShell.Services;

/// <summary>Una misura. Usi da 0 a 1, temperatura in gradi, rete in byte al secondo; null per ciò che non si sa.</summary>
public sealed record GameSample(double? Fps, double? Gpu, double? GpuTemperature, double Cpu, double Memory, double Down, double Up);

/// <summary>Misura il PC mentre si gioca, una volta al secondo e fuori dall'interfaccia.</summary>
public sealed class GameStats
{
    private CancellationTokenSource? _stop;
    private Task _work = Task.CompletedTask;

    /// <param name="report">Chiamato fuori dal thread dell'interfaccia.</param>
    public void Start(int process, Action<GameSample> report)
    {
        Stop();
        var token = (_stop = new CancellationTokenSource()).Token;
        // Una alla volta: quella di prima deve aver chiuso la sua sessione
        _work = _work.ContinueWith(_ =>
        {
            try
            {
                Measure(process, report, token);
            }
            catch (Exception ex)
            {
                App.Log("Metriche in gioco interrotte", ex);
            }
        }, TaskScheduler.Default);
    }

    public void Stop() => _stop?.Cancel();

    /// <summary>Aspetta che le misure siano finite: la sessione degli FPS resterebbe aperta in Windows.</summary>
    public void Close()
    {
        Stop();
        _work.Wait(4000);
    }

    private static void Measure(int process, Action<GameSample> report, CancellationToken token)
    {
        if (token.IsCancellationRequested) return;
        using var frames = new FrameCounter(process);
        using var gpu = new GpuStats();
        var system = new SystemStats();
        system.Cpu();
        var (down, up) = NetworkBytes();
        long before = Stopwatch.GetTimestamp();
        while (!token.WaitHandle.WaitOne(1000))
        {
            long now = Stopwatch.GetTimestamp();
            double seconds = (now - before) / (double)Stopwatch.Frequency;
            var (newDown, newUp) = NetworkBytes();
            var (used, total) = SystemStats.MemoryBytes();
            report(new GameSample(frames.Read(now), gpu.Usage(), gpu.Temperature(), system.Cpu(), used / total,
                Math.Max(0, newDown - down) / seconds, Math.Max(0, newUp - up) / seconds));
            (down, up, before) = (newDown, newUp, now);
        }
    }

    /// <summary>Solo le schede che portano a internet: quelle virtuali conterebbero due volte gli stessi dati.</summary>
    private static (long down, long up) NetworkBytes()
    {
        long down = 0, up = 0;
        try
        {
            foreach (var card in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (card.OperationalStatus != OperationalStatus.Up || card.GetIPProperties().GatewayAddresses.Count == 0) continue;
                var bytes = card.GetIPStatistics();
                down += bytes.BytesReceived;
                up += bytes.BytesSent;
            }
        }
        catch (NetworkInformationException)
        {
            // la rete sta cambiando: si riprova tra un secondo
        }
        return (down, up);
    }
}
