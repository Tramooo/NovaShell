using System.Collections.Concurrent;
using System.Diagnostics;
using System.Windows.Threading;
using static NovaShell.Services.WindowTools;

namespace NovaShell.Tiling;

/// <summary>
/// Fa scorrere in verticale le finestre di un workspace mentre entrano quelle di un altro, da solo o seguendo il mouse.
/// Come <see cref="WindowAnimator"/>, mostra un <see cref="WindowStage"/> davanti alle finestre vere. Quelle in arrivo
/// intanto compaiono sotto, già al loro posto: così anche le loro copie sono in diretta.
/// Disegna su un thread suo; quello dell'interfaccia gli lascia i comandi in coda e non aspetta mai un fotogramma.
/// </summary>
internal sealed class WorkspaceSlider : IDisposable
{
    // Quanto si aspettano i programmi: perché compaiano, si disegnino e poi spariscano
    private static readonly TimeSpan LongestStart = TimeSpan.FromMilliseconds(250), LongestEntry = TimeSpan.FromMilliseconds(120),
                                     Redraw = TimeSpan.FromMilliseconds(20), LongestExit = TimeSpan.FromMilliseconds(200),
                                     Fade = TimeSpan.FromMilliseconds(60);

    /// <summary>Le finestre di un workspace in arrivo.</summary>
    private sealed class Group
    {
        public required int Side; // 1 entra da sotto, -1 da sopra
        public required IReadOnlyList<IntPtr> Windows;
        public long AskedAt, SeenAt;
        public bool Drawn, Complete;
    }

    private sealed class Slide
    {
        public required PixelRect Area;
        public required HashSet<IntPtr> Leaving;
        public IntPtr Carried;
        public PixelRect CarriedFrom;
        public readonly List<Group> Groups = new();
        public readonly ManualResetEventSlim Ready = new();
        public WindowStage? Stage;
        public bool Failed;
        public volatile bool Dropped;          // va tolto subito

        public double Offset, From, To;
        public TimeSpan Length;
        public long Started;
        public Action? Arrived;                // null finché segue il mouse
        public bool Told;
        public IReadOnlyList<IntPtr>? Hiding;  // da qui in poi sta finendo
        public long HidingAt, FadeAt;
    }

    private readonly AutoResetEvent _wake = new(false);
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly ConcurrentQueue<(Slide slide, Action<Slide> change)> _changes = new();
    private Slide? _current;       // solo del thread dell'interfaccia
    private Slide? _now;           // solo del thread del disegno
    private volatile Slide? _next; // dall'uno all'altro
    private volatile bool _stopped;

    public WorkspaceSlider()
    {
        new Thread(Run) { IsBackground = true, Name = "Scorrimento workspace", Priority = ThreadPriority.AboveNormal }.Start();
    }

    /// <summary>Copre lo schermo con le copie delle finestre. Falso se non si può: il cambio va fatto di colpo.</summary>
    /// <param name="carried">La finestra che resta dov'è mentre le altre scorrono.</param>
    public bool Begin(PixelRect area, IEnumerable<IntPtr> leaving, IntPtr carried)
    {
        var slide = new Slide
        {
            Area = area, Leaving = leaving.ToHashSet(), Carried = carried,
            CarriedFrom = carried == IntPtr.Zero ? default : NativeWindows.VisibleRect(carried),
        };
        _next = slide;
        _wake.Set();
        bool ready = slide.Ready.Wait(LongestStart) && !slide.Failed;
        _current = ready ? slide : null;
        if (ready) return true;
        slide.Dropped = true; // se arriva tardi non serve più
        _wake.Set();
        return false;
    }

    /// <summary>Aggiunge un workspace vicino, appena mostrato.</summary>
    public void Enter(int side, IReadOnlyList<IntPtr> windows) =>
        Change(s => s.Groups.Add(new Group { Side = side, Windows = windows, AskedAt = Stopwatch.GetTimestamp() }));

    /// <summary>Sta dove dice il mouse.</summary>
    public void Follow(double offset) => Change(s => s.Offset = offset);

    /// <summary>Prosegue da solo fino a lì, poi avvisa sul thread dell'interfaccia.</summary>
    public void Release(double to, TimeSpan length, Action arrived) =>
        Change(s => (s.From, s.To, s.Length, s.Started, s.Arrived) = (s.Offset, to, length, 0, arrived));

    /// <summary>Scopre le finestre vere, appena quelle di troppo sono sparite.</summary>
    public void Close(IReadOnlyList<IntPtr> hiding) =>
        Change(s => (s.Hiding, s.HidingAt) = (hiding, Stopwatch.GetTimestamp()));

    /// <summary>Scopre le finestre vere adesso.</summary>
    public void Stop()
    {
        if (_current is { } slide) slide.Dropped = true;
        _current = null;
        _wake.Set();
    }

    private void Change(Action<Slide> change)
    {
        if (_current is not { } slide) return;
        _changes.Enqueue((slide, change));
        _wake.Set();
    }

    private void Run()
    {
        while (!_stopped)
        {
            _wake.WaitOne();
            while (!_stopped && Step())
                NativeWindows.WaitForFrame();
        }
        _now?.Stage?.Dispose();
    }

    /// <summary>Un fotogramma. Falso quando non c'è più niente da mostrare.</summary>
    private bool Step()
    {
        WindowStage.PumpMessages();
        if (_next is { } next)
        {
            _next = null;
            next.Stage = next.Dropped ? null : WindowStage.Create(next.Area, new Dictionary<IntPtr, WindowSnapshot>());
            next.Failed = next.Stage == null;
            if (next.Stage != null)
            {
                next.Stage.Show();
                NativeWindows.WaitForFrame(); // deve essere davanti prima che le finestre vere cambino
            }
            _now?.Stage?.Dispose();
            _now = next.Failed ? null : next;
            next.Ready.Set();
        }
        while (_changes.TryDequeue(out var item))
            if (item.slide == _now) item.change(_now);
        if (_now != null && (_now.Dropped || !Play(_now)))
        {
            _now.Stage!.Dispose();
            _now = null;
        }
        return _now != null;
    }

    private bool Play(Slide slide)
    {
        var stage = slide.Stage!;
        bool admitted = false;
        foreach (var group in slide.Groups) admitted |= Admit(stage, group);

        double done = 0;
        if (slide.Arrived != null)
        {
            if (slide.Started == 0 && slide.Groups.All(g => g.Drawn)) slide.Started = Stopwatch.GetTimestamp();
            double time = slide.Started == 0 ? 0 : slide.Length <= TimeSpan.Zero ? 1
                : Math.Min(1, Stopwatch.GetElapsedTime(slide.Started) / slide.Length);
            done = 1 - Math.Pow(1 - time, 3);
            slide.Offset = slide.From + (slide.To - slide.From) * done;
            if (time >= 1 && !slide.Told)
            {
                slide.Told = true;
                _ui.BeginInvoke(slide.Arrived);
            }
        }

        int offset = (int)Math.Round(slide.Offset), height = slide.Area.Height;
        foreach (IntPtr h in slide.Leaving) stage.DrawMoved(h, offset);
        foreach (var group in slide.Groups)
            foreach (IntPtr h in group.Windows)
                stage.DrawMoved(h, offset + group.Side * height);
        if (slide.Carried != IntPtr.Zero)
        {
            var at = WindowAnimator.Between(slide.CarriedFrom, NativeWindows.VisibleRect(slide.Carried), done);
            if (admitted) stage.Raise(slide.Carried, at); // chi è entrato le starebbe davanti
            else stage.Draw(slide.Carried, at);
        }
        stage.DrawStill(h => h == slide.Carried || slide.Leaving.Contains(h) || slide.Groups.Any(g => g.Windows.Contains(h)));

        if (slide.Hiding == null) return true;
        if (slide.FadeAt == 0)
        {
            if (slide.Hiding.Any(NativeWindows.IsWindowVisible) && Stopwatch.GetElapsedTime(slide.HidingAt) < LongestExit) return true;
            slide.FadeAt = Stopwatch.GetTimestamp();
        }
        double opacity = 1 - Stopwatch.GetElapsedTime(slide.FadeAt) / Fade;
        stage.SetOpacity(opacity);
        return opacity > 0;
    }

    /// <summary>Le finestre in arrivo entrano in scena tutte insieme, nell'ordine in cui sono sovrapposte.</summary>
    /// <returns>Vero se ne è entrata qualcuna.</returns>
    private static bool Admit(WindowStage stage, Group group)
    {
        if (group.Complete) return false;
        bool late = Stopwatch.GetElapsedTime(group.AskedAt) >= LongestEntry;
        if (group.SeenAt == 0 && group.Windows.All(IsReady)) group.SeenAt = Stopwatch.GetTimestamp();
        if (!late && group.Windows.Count > 0 && (group.SeenAt == 0 || Stopwatch.GetElapsedTime(group.SeenAt) < Redraw)) return false;

        foreach (IntPtr h in Enumerable.Reverse(NativeWindows.AllVisible()))
            if (group.Windows.Contains(h) && IsReady(h) && !NativeWindows.IsTopmost(h)) stage.Add(h); // se non si lascia copiare comparirà alla fine
        group.Drawn = true;
        group.Complete = group.SeenAt != 0; // chi è in ritardo entra appena può
        return true;
    }

    private static bool IsReady(IntPtr h) => NativeWindows.IsWindowVisible(h) && !NativeWindows.IsIconic(h);

    public void Dispose()
    {
        _stopped = true;
        Stop();
    }
}
