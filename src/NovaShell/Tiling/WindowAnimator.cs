using System.Diagnostics;
using System.Runtime.InteropServices;
using NovaShell.Services;
using static NovaShell.Services.WindowTools;

namespace NovaShell.Tiling;

/// <summary>
/// Fa scivolare le finestre al loro posto. Lavora su un thread suo, al ritmo dello schermo, così non dipende
/// da quanto è occupata l'interfaccia. Le finestre sono di altri programmi: a chi è lento a ridisegnarsi
/// manda meno passi, ma l'arrivo è sempre allo stesso momento.
/// </summary>
internal sealed class WindowAnimator : IDisposable
{
    private const double Duration = 220;
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(60);

    [DllImport("dwmapi.dll")] private static extern int DwmFlush();

    private sealed class Motion
    {
        public required PixelRect From, To;
        public required TimeSpan Length;
        public long Started;
        public PixelRect Before, Sent; // posizione prima dell'ultimo passo, e passo richiesto
        public long SentAt;
    }

    private readonly Dictionary<IntPtr, Motion> _motions = new();
    private readonly AutoResetEvent _wake = new(false);
    private volatile bool _stopped;

    public WindowAnimator()
    {
        new Thread(Run) { IsBackground = true, Name = "Animazione finestre", Priority = ThreadPriority.AboveNormal }.Start();
    }

    public bool IsMoving(IntPtr h)
    {
        lock (_motions) return _motions.ContainsKey(h);
    }

    /// <summary>Ferma la finestra dov'è, per esempio perché l'utente l'ha afferrata.</summary>
    public void Cancel(IntPtr h)
    {
        lock (_motions) _motions.Remove(h);
    }

    /// <param name="slide">Falso per arrivare subito.</param>
    public void MoveTo(IntPtr h, PixelRect to, bool slide)
    {
        double scale = Config.Current.AnimateWindows ? Config.Current.AnimationScale : 0;
        slide &= scale > 0 && NativeWindows.IsWindowVisible(h) && !NativeWindows.IsIconic(h);
        lock (_motions)
        {
            _motions.TryGetValue(h, out var current);
            if (slide && current != null && current.To.Equals(to)) return; // ci sta già andando

            var from = NativeWindows.FullRect(h);
            if (!slide || from.Equals(to))
            {
                _motions.Remove(h);
                if (current != null || !from.Equals(to)) NativeWindows.SetRect(h, to);
                return;
            }
            _motions[h] = new Motion
            { From = from, To = to, Length = TimeSpan.FromMilliseconds(Duration * scale), Started = Stopwatch.GetTimestamp() };
        }
        _wake.Set();
    }

    private void Run()
    {
        while (!_stopped)
        {
            _wake.WaitOne();
            while (!_stopped && Step())
                if (DwmFlush() != 0) Thread.Sleep(8); // aspetta il prossimo fotogramma
        }
    }

    /// <summary>Un fotogramma per tutte le finestre in movimento. Falso quando sono arrivate tutte.</summary>
    private bool Step()
    {
        lock (_motions)
        {
            foreach (var (h, motion) in _motions.ToList())
            {
                // Chiusa, nascosta, ridotta o ingrandita a metà strada: al suo posto ci penserà il prossimo riordino
                if (!NativeWindows.IsWindowVisible(h) || NativeWindows.IsIconic(h) || NativeWindows.IsZoomed(h))
                {
                    _motions.Remove(h);
                    continue;
                }

                double progress = Stopwatch.GetElapsedTime(motion.Started) / motion.Length;
                if (progress >= 1)
                {
                    NativeWindows.SetRect(h, motion.To); // l'arrivo si manda sempre
                    _motions.Remove(h);
                    continue;
                }

                var now = NativeWindows.FullRect(h);
                bool waiting = motion.SentAt != 0 && now.Equals(motion.Before) && Stopwatch.GetElapsedTime(motion.SentAt) < Patience;
                if (waiting) continue; // non ha ancora eseguito il passo di prima

                double eased = 1 - Math.Pow(1 - progress, 3);
                var next = Between(motion.From, motion.To, eased);
                if (next.Equals(motion.Sent) || next.Equals(now)) continue;
                (motion.Before, motion.Sent, motion.SentAt) = (now, next, Stopwatch.GetTimestamp());
                NativeWindows.SetRect(h, next);
            }
            return _motions.Count > 0;
        }
    }

    /// <summary>Si muovono i bordi, non le dimensioni: quelli vicini di due finestre restano alla stessa distanza.</summary>
    private static PixelRect Between(PixelRect a, PixelRect b, double t) => new()
    {
        Left = Mix(a.Left, b.Left, t), Top = Mix(a.Top, b.Top, t),
        Right = Mix(a.Right, b.Right, t), Bottom = Mix(a.Bottom, b.Bottom, t),
    };

    private static int Mix(int a, int b, double t) => (int)Math.Round(a + (b - a) * t);

    /// <summary>Uscendo porta subito a destinazione le finestre in viaggio.</summary>
    public void Dispose()
    {
        _stopped = true;
        lock (_motions)
        {
            foreach (var (h, motion) in _motions) NativeWindows.SetRect(h, motion.To);
            _motions.Clear();
        }
        _wake.Set();
    }
}
