using System.Diagnostics;
using NovaShell.Services;
using static NovaShell.Services.WindowTools;

namespace NovaShell.Tiling;

/// <summary>
/// Fa scivolare le finestre al loro posto. Sono di altri programmi, che a ogni cambio di misura devono ridisegnarsi:
/// farlo a ogni passo sarebbe lento e il contenuto ballerebbe. Quindi l'utente vede un <see cref="WindowStage"/>,
/// mentre sotto ogni finestra cambia misura una volta sola, all'inizio. Chi si allarga viene scoperto dai bordi;
/// chi si stringe passa sfumando da un'immagine di com'era (<see cref="WindowSnapshot"/>) a com'è diventato.
/// Lavora su un thread suo, al ritmo dello schermo, così non dipende da quanto è occupata l'interfaccia.
/// </summary>
internal sealed class WindowAnimator : IDisposable
{
    private const double Duration = 220;

    // Quanto si aspettano i programmi: perché si allarghino prima di partire, e perché si ridisegnino prima di mostrarli
    private static readonly TimeSpan Redraw = TimeSpan.FromMilliseconds(25), LongestStart = TimeSpan.FromMilliseconds(90),
                                     LastRedraw = TimeSpan.FromMilliseconds(60), LongestEnd = TimeSpan.FromMilliseconds(250),
                                     Fade = TimeSpan.FromMilliseconds(70), Blend = TimeSpan.FromMilliseconds(130);

    private sealed class Motion
    {
        public required PixelRect Area;      // dentro la cornice dello schermo
        public required PixelRect From, To;  // parte visibile
        public required PixelRect Final;     // rettangolo da dare a Windows, con i bordi invisibili
        public required TimeSpan Length;
        public PixelRect Seen;               // dove la vede l'utente
        public PixelRect Asked;              // ultimo rettangolo chiesto a Windows
        public long AskedAt, AcceptedAt, Started;
        public bool Prepared, AtOnce, Entering;
    }

    private sealed class Scene
    {
        public required WindowStage Stage;
        public required Dictionary<IntPtr, WindowSnapshot> Snapshots;
        public long FadeAt;
    }

    private readonly Dictionary<IntPtr, Motion> _motions = new();
    private readonly Dictionary<PixelRect, Scene> _scenes = new(); // una per schermo, solo del thread dell'animazione
    private readonly AutoResetEvent _wake = new(false);
    private volatile bool _stopped, _dropped;

    public WindowAnimator()
    {
        new Thread(Run) { IsBackground = true, Name = "Animazione finestre", Priority = ThreadPriority.AboveNormal }.Start();
    }

    public bool IsMoving(IntPtr h)
    {
        lock (_motions) return _motions.ContainsKey(h);
    }

    /// <summary>La finestra non c'è più.</summary>
    public void Forget(IntPtr h)
    {
        lock (_motions) _motions.Remove(h);
    }

    /// <summary>Porta tutte le finestre a destinazione adesso, per esempio perché l'utente ne ha afferrata una.</summary>
    public void Finish()
    {
        lock (_motions)
        {
            foreach (var (h, motion) in _motions) NativeWindows.SetRect(h, motion.Final);
            _motions.Clear();
            _dropped = true;
        }
        _wake.Set();
    }

    /// <summary>Gli spostamenti chiesti qui dentro partono nello stesso fotogramma.</summary>
    public void Together(Action moves)
    {
        lock (_motions) moves();
    }

    /// <param name="area">Spazio dentro la cornice dello schermo di arrivo.</param>
    /// <param name="to">Dove deve vedersi la finestra.</param>
    /// <param name="final">Lo stesso posto compresi i bordi invisibili.</param>
    /// <param name="slide">Falso per arrivare subito.</param>
    /// <param name="enter">Da dove entra una finestra appena arrivata; null se parte da dov'è.</param>
    public void MoveTo(IntPtr h, PixelRect area, PixelRect to, PixelRect final, bool slide, PixelRect? enter = null)
    {
        double scale = Config.Current.AnimateWindows ? Config.Current.AnimationScale : 0;
        slide &= scale > 0 && NativeWindows.IsWindowVisible(h) && !NativeWindows.IsIconic(h);
        lock (_motions)
        {
            _motions.TryGetValue(h, out var current);
            if (slide && current != null && current.Final.Equals(final)) return; // ci sta già andando

            var from = current?.Seen ?? enter ?? NativeWindows.VisibleRect(h);
            bool entering = current?.Entering ?? enter != null;
            slide &= WindowStage.Intersects(from, area); // da uno schermo all'altro non c'è un percorso da mostrare
            if (!slide || (current == null && !entering && NativeWindows.FullRect(h).Equals(final)))
            {
                _motions.Remove(h);
                if (current != null || !NativeWindows.FullRect(h).Equals(final)) NativeWindows.SetRect(h, final);
                else Arrival.Placed(h);
                return;
            }
            _motions[h] = new Motion
            {
                Area = area, From = from, To = to, Final = final, Seen = from, Asked = NativeWindows.FullRect(h),
                Length = TimeSpan.FromMilliseconds(Duration * scale),
                Entering = entering, AtOnce = current is { Started: not 0 }, // era già in viaggio: cambia direzione senza fermarsi
            };
        }
        _wake.Set();
    }

    private void Run()
    {
        while (!_stopped)
        {
            _wake.WaitOne();
            while (Step() && !_stopped)
                NativeWindows.WaitForFrame();
        }
        CloseScenes();
    }

    private void CloseScenes()
    {
        foreach (var scene in _scenes.Values) Close(scene);
        _scenes.Clear();
    }

    private static void Close(Scene scene)
    {
        scene.Stage.Dispose();
        foreach (var snapshot in scene.Snapshots.Values) snapshot.Dispose();
    }

    /// <summary>Un fotogramma per tutti gli schermi. Falso quando non si muove più nulla.</summary>
    private bool Step()
    {
        lock (_motions)
        {
            if (_dropped) CloseScenes();
            _dropped = false;
            WindowStage.PumpMessages();

            foreach (var (h, _) in _motions.ToList())
            {
                // Chiusa, nascosta, ridotta o ingrandita a metà strada: al suo posto ci penserà il prossimo riordino
                if (!NativeWindows.IsWindowVisible(h) || NativeWindows.IsIconic(h) || NativeWindows.IsZoomed(h)) _motions.Remove(h);
            }

            foreach (var area in _motions.Values.Select(m => m.Area).Concat(_scenes.Keys).Distinct().ToList())
            {
                var moving = _motions.Where(m => m.Value.Area.Equals(area)).ToList();
                if (Play(area, moving)) continue;
                foreach (var (h, _) in moving) _motions.Remove(h);
                if (_scenes.Remove(area, out var scene)) Close(scene);
            }
            return _motions.Count > 0 || _scenes.Count > 0;
        }
    }

    /// <summary>Un fotogramma di uno schermo. Falso quando è finita.</summary>
    private bool Play(PixelRect area, List<KeyValuePair<IntPtr, Motion>> moving)
    {
        // Prima di tutto il palco: copre le finestre appena aperte, che sono ancora nel posto scelto dal loro programma
        if (!_scenes.TryGetValue(area, out var scene)) scene = SetStage(area, moving, null, []);

        // Chi entra comincia subito a prendere la sua misura: intanto si preparano gli altri
        if (scene != null)
        {
            foreach (var (h, motion) in moving)
                if (!motion.Prepared && motion.Entering) Prepare(h, motion, atFinalSize: true);
        }

        // Chi si stringe lascia un'immagine di com'era. Serve un palco nuovo, perché deve stare sotto la copia in diretta
        var fresh = new Dictionary<IntPtr, WindowSnapshot>();
        foreach (var (h, motion) in moving)
        {
            if (scene == null || motion.Prepared || !Shrinks(motion)) continue;
            if (scene.Snapshots.TryGetValue(h, out var old) && Covered(old) < 1) continue; // sta ancora sfumando
            if (WindowSnapshot.Take(h) is { } snapshot) fresh[h] = snapshot;
        }
        if (fresh.Count > 0) scene = SetStage(area, moving, scene, fresh);
        if (scene == null || moving.Any(m => !scene.Stage.Add(m.Key)))
        {
            foreach (var (h, motion) in moving) NativeWindows.SetRect(h, motion.Final); // senza copia si arriva subito
            return false;
        }

        foreach (var (h, motion) in moving)
            if (!motion.Prepared) Prepare(h, motion, atFinalSize: scene.Snapshots.ContainsKey(h));

        // Partono insieme, quando chi si allarga ha già la misura nuova
        var waiting = moving.Where(m => m.Value.Started == 0).ToList();
        if (waiting.All(m => m.Value.AtOnce || scene.Snapshots.ContainsKey(m.Key) || IsReady(m.Key, m.Value, Redraw, LongestStart)))
            foreach (var (_, motion) in waiting) motion.Started = Stopwatch.GetTimestamp();

        bool arrived = true;
        foreach (var (h, motion) in moving)
        {
            double progress = motion.Started == 0 ? 0 : Math.Min(1, Stopwatch.GetElapsedTime(motion.Started) / motion.Length);
            motion.Seen = Between(motion.From, motion.To, 1 - Math.Pow(1 - progress, 3));
            if (progress >= 1) Ask(h, motion, motion.Final);
            arrived &= progress >= 1 && IsReady(h, motion, LastRedraw, LongestEnd);

            scene.Snapshots.TryGetValue(h, out var snapshot);
            if (snapshot is { CoveredAt: 0 } && IsReady(h, motion, Redraw, LongestEnd)) snapshot.CoveredAt = Stopwatch.GetTimestamp();
            double covered = Covered(snapshot);
            arrived &= covered >= 1;
            scene.Stage.Draw(h, motion.Seen, covered);
        }
        scene.Stage.DrawStill(h => _motions.ContainsKey(h));

        if (!arrived) scene.FadeAt = 0;
        else if (scene.FadeAt == 0) scene.FadeAt = Stopwatch.GetTimestamp();
        double opacity = scene.FadeAt == 0 ? 1 : 1 - Stopwatch.GetElapsedTime(scene.FadeAt) / Fade;
        scene.Stage.SetOpacity(opacity);
        return opacity > 0;
    }

    /// <summary>Mette davanti un palco nuovo, al posto di quello di prima. Se non si può resta quello di prima.</summary>
    private Scene? SetStage(PixelRect area, List<KeyValuePair<IntPtr, Motion>> moving, Scene? before, Dictionary<IntPtr, WindowSnapshot> fresh)
    {
        var snapshots = new Dictionary<IntPtr, WindowSnapshot>(before?.Snapshots ?? []);
        foreach (var (h, snapshot) in fresh) snapshots[h] = snapshot;
        if (WindowStage.Create(area, snapshots) is not { } stage)
        {
            foreach (var snapshot in fresh.Values) snapshot.Dispose();
            return before;
        }
        foreach (var (h, motion) in moving)
            if (stage.Add(h)) stage.Draw(h, motion.Seen, Covered(snapshots.GetValueOrDefault(h)));
        stage.Show();
        NativeWindows.WaitForFrame(); // deve essere davanti prima che le finestre vere si muovano
        if (before != null)
        {
            before.Stage.Dispose();
            foreach (IntPtr h in fresh.Keys)
                if (before.Snapshots.TryGetValue(h, out var old)) old.Dispose();
        }
        return _scenes[area] = new Scene { Stage = stage, Snapshots = snapshots };
    }

    private static bool Shrinks(Motion motion) =>
        !motion.Entering && (motion.Final.Width < motion.Asked.Width - 4 || motion.Final.Height < motion.Asked.Height - 4);

    /// <summary>Quanto l'immagine ferma è coperta dalla copia in diretta, da 0 a 1.</summary>
    private static double Covered(WindowSnapshot? snapshot) =>
        snapshot == null ? 1 : snapshot.CoveredAt == 0 ? 0 : Math.Min(1, Stopwatch.GetElapsedTime(snapshot.CoveredAt) / Blend);

    /// <summary>Se deve allargarsi lo fa subito, di nascosto: così il contenuto da scoprire è già pronto.</summary>
    /// <param name="atFinalSize">Può prendere subito la misura finale, anche se è più piccola.</param>
    private static void Prepare(IntPtr h, Motion motion, bool atFinalSize)
    {
        motion.Prepared = true;
        if (motion.Asked.Equals(motion.Final)) Arrival.Placed(h); // è nata già dove doveva andare
        if (atFinalSize)
        {
            Ask(h, motion, motion.Final);
            return;
        }
        var now = motion.Asked;
        int width = Math.Max(now.Width, motion.Final.Width), height = Math.Max(now.Height, motion.Final.Height);
        if (width == now.Width && height == now.Height) return;

        // Dentro lo schermo: sporgendo si vedrebbe su quello accanto
        int x = Math.Max(Math.Min(motion.Final.Left, motion.Area.Right - width), motion.Area.Left);
        int y = Math.Max(Math.Min(motion.Final.Top, motion.Area.Bottom - height), motion.Area.Top);
        if (width == motion.Final.Width) x = motion.Final.Left;
        if (height == motion.Final.Height) y = motion.Final.Top;
        Ask(h, motion, new PixelRect { Left = x, Top = y, Right = x + width, Bottom = y + height });
    }

    private static void Ask(IntPtr h, Motion motion, PixelRect rect)
    {
        if (motion.Asked.Equals(rect)) return;
        (motion.Asked, motion.AskedAt, motion.AcceptedAt) = (rect, Stopwatch.GetTimestamp(), 0);
        NativeWindows.SetRect(h, rect);
    }

    /// <summary>La finestra ha la misura chiesta da abbastanza tempo per essersi ridisegnata, oppure non si può aspettare oltre.</summary>
    private static bool IsReady(IntPtr h, Motion motion, TimeSpan redraw, TimeSpan longest)
    {
        if (motion.AskedAt == 0) return true; // non le è stato chiesto nulla
        if (motion.AcceptedAt == 0 && NativeWindows.FullRect(h).Equals(motion.Asked)) motion.AcceptedAt = Stopwatch.GetTimestamp();
        return (motion.AcceptedAt != 0 && Stopwatch.GetElapsedTime(motion.AcceptedAt) >= redraw)
               || Stopwatch.GetElapsedTime(motion.AskedAt) >= longest;
    }

    /// <summary>Si muovono i bordi, non le dimensioni: quelli vicini di due finestre restano alla stessa distanza.</summary>
    public static PixelRect Between(PixelRect a, PixelRect b, double t) => new()
    {
        Left = Mix(a.Left, b.Left, t), Top = Mix(a.Top, b.Top, t),
        Right = Mix(a.Right, b.Right, t), Bottom = Mix(a.Bottom, b.Bottom, t),
    };

    private static int Mix(int a, int b, double t) => (int)Math.Round(a + (b - a) * t);

    /// <summary>Uscendo porta subito a destinazione le finestre in viaggio.</summary>
    public void Dispose()
    {
        _stopped = true;
        Finish();
    }
}
