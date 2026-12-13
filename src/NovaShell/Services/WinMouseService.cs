using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using NovaShell.Tiling;

namespace NovaShell.Services;

/// <summary>
/// I gesti del mouse con il tasto Win: rotellina e trascinamento con il tasto centrale.
/// Ascolta il mouse solo mentre Win è premuto, sul thread di <see cref="WinKeyService"/>: il resto del tempo non c'è.
/// </summary>
public sealed class WinMouseService
{
    private const int WH_MOUSE_LL = 14, WM_MOUSEMOVE = 0x200, WM_MBUTTONDOWN = 0x207, WM_MBUTTONUP = 0x208, WM_MOUSEWHEEL = 0x20A;
    private const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C;
    private const int Notch = 120, DragStart = 8;

    // Una rotellina lanciata a ruota libera attraverserebbe tutti i workspace in un colpo
    private static readonly TimeSpan BetweenSteps = TimeSpan.FromMilliseconds(120), SpeedWindow = TimeSpan.FromMilliseconds(100);

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInfo
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public IntPtr Extra;
    }

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint threadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);

    private readonly HookProc _proc; // tiene vivo il delegato finché Windows lo usa
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly WinKeyService _keys;
    private readonly Queue<(long at, int y)> _recent = new();
    private IntPtr _hook;
    private static volatile bool _pressed;
    private bool _dragging, _winDown;
    private int _startY, _wheel, _offset;
    private long _steppedAt;
    private int _movePending;

    /// <summary>Il tasto centrale è premuto per un gesto. Windows non lo sa: ai programmi quel clic non arriva.</summary>
    public static bool IsPressed => _pressed;

    /// <summary>Rotellina: +1 per il workspace successivo, -1 per il precedente; vero se va portata anche la finestra.</summary>
    public Action<int, bool>? Step { get; set; }
    public Action? DragBegan { get; set; }
    /// <summary>Di quanti pixel si è spostato il mouse, in verticale.</summary>
    public Action<int>? DragMoved { get; set; }
    /// <summary>Spostamento e velocità, in pixel al secondo, quando si lascia il tasto.</summary>
    public Action<int, double>? DragEnded { get; set; }

    public WinMouseService(WinKeyService keys)
    {
        _proc = OnMouse;
        _keys = keys;
        keys.WinChanged = OnWin;
    }

    /// <summary>Sul thread dei tasti, fuori dal loro hook.</summary>
    private void OnWin(bool down)
    {
        _winDown = down;
        if (!down)
        {
            if (!_pressed) Stop(); // trascinando si può lasciare Win per primo
        }
        else if (_hook == IntPtr.Zero && Config.Current.WorkspaceGestures && !IsPlaying())
        {
            _wheel = 0;
            _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
            if (_hook == IntPtr.Zero) App.Log($"Gesti del mouse non disponibili (errore {Marshal.GetLastWin32Error()})");
        }
    }

    /// <summary>Un gioco o un video a schermo intero: il mouse è suo.</summary>
    private static bool IsPlaying()
    {
        IntPtr h = WindowTools.GetForegroundWindow();
        return h != IntPtr.Zero && NativeWindows.ProcessOf(h) != Environment.ProcessId && NativeWindows.IsFullScreen(h);
    }

    private void Stop()
    {
        if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
        _pressed = _dragging = false;
    }

    private IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && Handle(wParam.ToInt32(), Marshal.PtrToStructure<MouseInfo>(lParam))) return 1;
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    /// <summary>Vero se i programmi non devono vederlo.</summary>
    private bool Handle(int message, MouseInfo mouse)
    {
        if (_pressed)
        {
            if (message == WM_MOUSEMOVE) Move(mouse.Y);
            else if (message == WM_MBUTTONUP)
            {
                Release(mouse.Y);
                return true;
            }
            return message == WM_MOUSEWHEEL;
        }
        if (message is not (WM_MBUTTONDOWN or WM_MOUSEWHEEL)) return false;
        if (!IsDown(VK_LWIN) && !IsDown(VK_RWIN))
        {
            // Lasciato senza che lo si vedesse, per esempio bloccando il PC
            Dispatcher.CurrentDispatcher.BeginInvoke(Stop);
            return false;
        }
        if (IsDown(VK_CONTROL) || IsDown(VK_MENU)) return false;

        _keys.Use();
        if (message == WM_MBUTTONDOWN)
        {
            (_pressed, _dragging, _startY) = (true, false, mouse.Y);
            Volatile.Write(ref _offset, 0);
            _recent.Clear();
            return true;
        }

        int delta = (short)(mouse.Data >> 16);
        if (Math.Sign(delta) != Math.Sign(_wheel)) _wheel = 0;
        _wheel += delta; // le rotelline più fini mandano frazioni di scatto
        if (Math.Abs(_wheel) < Notch) return true;
        int step = -Math.Sign(_wheel);
        _wheel = 0;
        if (_steppedAt != 0 && Stopwatch.GetElapsedTime(_steppedAt) < BetweenSteps) return true;
        _steppedAt = Stopwatch.GetTimestamp();
        bool carry = IsDown(VK_SHIFT);
        _ui.BeginInvoke(() => Step?.Invoke(step, carry));
        return true;
    }

    private void Move(int y)
    {
        _recent.Enqueue((Stopwatch.GetTimestamp(), y));
        while (_recent.Count > 2 && Stopwatch.GetElapsedTime(_recent.Peek().at) > SpeedWindow) _recent.Dequeue();

        if (!_dragging)
        {
            if (Math.Abs(y - _startY) < DragStart) return;
            _dragging = true;
            _startY = y; // parte da fermo, senza saltare
            _ui.BeginInvoke(() => DragBegan?.Invoke());
        }
        Volatile.Write(ref _offset, y - _startY);
        // Il mouse può mandare mille movimenti al secondo: ne resta in coda uno solo, che legge l'ultimo
        if (Interlocked.Exchange(ref _movePending, 1) != 0) return;
        _ui.BeginInvoke(() =>
        {
            Interlocked.Exchange(ref _movePending, 0);
            DragMoved?.Invoke(Volatile.Read(ref _offset));
        });
    }

    private void Release(int y)
    {
        if (_dragging)
        {
            int offset = y - _startY;
            double speed = 0;
            if (_recent.TryPeek(out var first) && Stopwatch.GetElapsedTime(first.at) is { TotalMilliseconds: > 5 and < 200 } time)
                speed = (y - first.y) / time.TotalSeconds;
            _ui.BeginInvoke(() => DragEnded?.Invoke(offset, speed));
        }
        _pressed = _dragging = false;
        if (!_winDown) Dispatcher.CurrentDispatcher.BeginInvoke(Stop);
    }

    private static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;
}
