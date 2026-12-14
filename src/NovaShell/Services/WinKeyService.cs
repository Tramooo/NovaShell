using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Threading;

namespace NovaShell.Services;

/// <summary>
/// Il tasto Win premuto da solo apre il launcher al posto del menu Start.
/// Le combinazioni in <c>shortcuts</c> le gestisce NovaShell, le altre (Win+E, Win+L, ...) restano di Windows.
///
/// Un hook vede il tasto Win rilasciato "pulito" e invia un tasto che le tastiere non hanno, registrato come scorciatoia:
/// così Windows non apre Start e concede a NovaShell il primo piano, che un hook da solo non avrebbe.
/// </summary>
public sealed class WinKeyService : IDisposable
{
    private const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104;
    private const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_NEUTRAL = 0xE8;
    private const int VK_VOLUME_MUTE = 0xAD, VK_VOLUME_DOWN = 0xAE, VK_VOLUME_UP = 0xAF;
    private const uint LLKHF_INJECTED = 0x10, INPUT_KEYBOARD = 1, KEYEVENTF_EXTENDEDKEY = 1, KEYEVENTF_KEYUP = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyInfo
    {
        public uint Vk, Scan, Flags, Time;
        public IntPtr Extra;
    }

    // Dimensione di INPUT a 64 bit: 40 byte, perché l'unione contiene anche i dati del mouse
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct KeyInput
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Vk;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint Flags;
    }

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint threadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, KeyInput[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vk);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);

    // Tasti che le tastiere normali non hanno
    private static readonly Key[] Candidates = [Key.F22, Key.F21, Key.F20, Key.F19, Key.F18, Key.F17, Key.F16, Key.F15];

    private readonly ushort _signalKey;
    private readonly HookProc _proc; // tiene vivo il delegato finché Windows lo usa
    private Dispatcher? _dispatcher;
    private IntPtr _hook;
    private bool _aloneSoFar, _used, _winDown;
    private volatile IReadOnlyDictionary<(ModifierKeys, Key), Action> _shortcuts;
    private volatile Action<Shortcut?>? _capture;
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    /// <summary>Tasti del volume: +1 alza, -1 abbassa, 0 muto. Windows non li vede, così non mostra il suo indicatore.</summary>
    public Action<int>? VolumeKey { get; set; }

    /// <summary>Win premuto o lasciato, anche insieme ad altri tasti. Chiamata sul thread dei tasti, fuori dall'hook.</summary>
    public Action<bool>? WinChanged { get; set; }

    private readonly HashSet<uint> _held = new(); // tasti trattenuti: Windows non li vede premuti

    /// <param name="action">Win premuto da solo.</param>
    /// <param name="shortcuts">Combinazioni con Win: modificatori aggiuntivi e tasto.</param>
    public WinKeyService(HotkeyService hotkeys, Action action, IReadOnlyDictionary<(ModifierKeys, Key), Action> shortcuts)
    {
        _proc = OnKey;
        _shortcuts = shortcuts;

        // Qualche programma potrebbe usarne uno: prende il primo libero
        var free = Candidates.FirstOrDefault(key => hotkeys.Register(ModifierKeys.None, key, action, logFailure: false));
        if (free == Key.None)
        {
            App.Log("Tasto Win non disponibile: nessun tasto libero");
            return;
        }
        _signalKey = (ushort)KeyInterop.VirtualKeyFromKey(free);

        // Thread dedicato: ogni tasto del PC passa di qui, quindi non deve mai aspettare l'interfaccia
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
            if (_hook == IntPtr.Zero) App.Log($"Tasto Win non disponibile (errore {Marshal.GetLastWin32Error()})");
            ready.Set();
            Dispatcher.Run();
            if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
        })
        { IsBackground = true, Name = "Tasto Win", Priority = ThreadPriority.Highest };
        thread.Start();
        ready.Wait();
    }

    public void SetShortcuts(IReadOnlyDictionary<(ModifierKeys, Key), Action> shortcuts) => _shortcuts = shortcuts;

    /// <summary>La prossima combinazione con Win va a <paramref name="done"/> invece di agire; null se si preme Esc.</summary>
    public bool Capture(Action<Shortcut?> done)
    {
        if (_hook == IntPtr.Zero) return false;
        _capture = done;
        return true;
    }

    public void CancelCapture() => _capture = null;

    private IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var key = Marshal.PtrToStructure<KeyInfo>(lParam);
            // Anche inviati da altri programmi, come quelli di tastiere e mouse con tasti configurabili
            if (key.Vk is VK_VOLUME_MUTE or VK_VOLUME_DOWN or VK_VOLUME_UP && TryVolume(key.Vk, wParam.ToInt32() is WM_KEYDOWN or WM_SYSKEYDOWN)) return 1;
            if (key.Vk is VK_LWIN or VK_RWIN && WinChanged is { } changed)
            {
                bool pressed = wParam.ToInt32() is WM_KEYDOWN or WM_SYSKEYDOWN;
                if (pressed != _winDown) _dispatcher!.BeginInvoke(DispatcherPriority.Send, () => changed(pressed));
                _winDown = pressed;
            }
            if ((key.Flags & LLKHF_INJECTED) == 0)
            {
                bool isWin = key.Vk is VK_LWIN or VK_RWIN;
                bool down = wParam.ToInt32() is WM_KEYDOWN or WM_SYSKEYDOWN;

                if (!isWin && TryShortcut(key.Vk, down)) return 1;

                if (down)
                {
                    if (!isWin) _aloneSoFar = false;
                    else if (!IsDown((int)key.Vk)) (_aloneSoFar, _used) = (!IsDown(VK_SHIFT) && !IsDown(VK_CONTROL) && !IsDown(VK_MENU), false);
                }
                else if (isWin && (_aloneSoFar || _used))
                {
                    KeyInput[] inputs =
                    [
                        // Un tasto neutro mentre Win è premuto: Windows la considera una combinazione e non apre Start.
                        // Va mandato adesso anche se Win è già servito: con il mouse la tastiera continua a ripetere Win,
                        // e ogni ripetizione cancella quello di prima
                        Press(VK_NEUTRAL, 0), Press(VK_NEUTRAL, KEYEVENTF_KEYUP),
                        Press((ushort)key.Vk, KEYEVENTF_KEYUP | KEYEVENTF_EXTENDEDKEY),
                        .. _aloneSoFar ? new[] { Press(_signalKey, 0), Press(_signalKey, KEYEVENTF_KEYUP) } : [],
                    ];
                    _aloneSoFar = _used = false;
                    // Trattiene il rilascio originale: lo sostituisce quello in coda
                    if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<KeyInput>()) == inputs.Length) return 1;
                }
            }
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    private bool TryVolume(uint vk, bool down)
    {
        if (!down) return _held.Remove(vk);
        if (VolumeKey is not { } act) return false;
        bool repeated = !_held.Add(vk);
        if (vk != VK_VOLUME_MUTE) _ui.BeginInvoke(() => act(vk == VK_VOLUME_UP ? 1 : -1));
        else if (!repeated) _ui.BeginInvoke(() => act(0));
        return true;
    }

    /// <summary>Vero se il tasto va trattenuto, perché fa parte di una combinazione nostra.</summary>
    private bool TryShortcut(uint vk, bool down)
    {
        if (!down) return _held.Remove(vk);
        if (_capture != null && vk == 0x1B) // Esc
        {
            EndCapture(null);
            _held.Add(vk);
            return true;
        }
        if (!IsDown(VK_LWIN) && !IsDown(VK_RWIN)) return false;

        var modifiers = ModifierKeys.None;
        if (IsDown(VK_SHIFT)) modifiers |= ModifierKeys.Shift;
        if (IsDown(VK_CONTROL)) modifiers |= ModifierKeys.Control;
        if (IsDown(VK_MENU)) modifiers |= ModifierKeys.Alt;
        var key = KeyInterop.KeyFromVirtualKey((int)vk);
        Action? action = null;
        if (_capture != null)
        {
            // Shift, Ctrl e Alt da soli: si aspetta il tasto vero
            if (key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.None) return false;
            EndCapture(new Shortcut(modifiers, key));
        }
        else if (!_shortcuts.TryGetValue((modifiers, key), out action)) return false;

        _aloneSoFar = false;
        bool repeated = !_held.Add(vk);
        // Tenendo premuto si ripete solo il ridimensionamento: chiudere o spostare a raffica farebbe danni
        bool canRepeat = modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key is Key.Left or Key.Up or Key.Right or Key.Down;
        if (action != null && (!repeated || canRepeat)) _ui.BeginInvoke(action);

        if (!repeated) Use();
        return true;
    }

    /// <summary>Win è servito a qualcosa. Windows vede solo lui premuto: senza un altro tasto aprirebbe Start al rilascio.</summary>
    internal void Use()
    {
        (_aloneSoFar, _used) = (false, true);
        var neutral = new[] { Press(VK_NEUTRAL, 0), Press(VK_NEUTRAL, KEYEVENTF_KEYUP) };
        SendInput((uint)neutral.Length, neutral, Marshal.SizeOf<KeyInput>());
    }

    /// <summary>Ctrl+V nella finestra in primo piano.</summary>
    public static void SendPaste()
    {
        KeyInput[] inputs = [Press(VK_CONTROL, 0), Press(0x56, 0), Press(0x56, KEYEVENTF_KEYUP), Press(VK_CONTROL, KEYEVENTF_KEYUP)];
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<KeyInput>());
    }

    private void EndCapture(Shortcut? shortcut)
    {
        var done = _capture;
        _capture = null;
        if (done != null) _ui.BeginInvoke(() => done(shortcut));
    }

    private static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private static KeyInput Press(ushort vk, uint flags) => new() { Type = INPUT_KEYBOARD, Vk = vk, Flags = flags };

    public void Dispose() => _dispatcher?.InvokeShutdown();
}
