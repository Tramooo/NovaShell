using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NovaShell.Services;

namespace NovaShell.Views;

/// <summary>
/// Scurisce il workspace sotto le finestre messe da parte. La trasparenza la applica Windows e non WPF,
/// che su uno schermo intero a ogni passo della dissolvenza ridisegnerebbe tutto.
/// </summary>
internal sealed class DimWindow : Window
{
    private const int GWL_EXSTYLE = -20, WS_EX_LAYERED = 0x80000, WM_STYLECHANGING = 0x7C;

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int index, int value);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);

    private const double Darkness = 0.55;

    private static readonly DependencyProperty LevelProperty = DependencyProperty.Register("Level", typeof(double), typeof(DimWindow),
        new PropertyMetadata(0.0, (window, e) => ((DimWindow)window).SetLevel((double)e.NewValue)));

    public IntPtr Handle { get; }

    public event Action? Clicked;

    public DimWindow()
    {
        Title = "NovaShell Ombra";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Brushes.Black;
        Handle = WindowTools.HandleOf(this);
        WindowTools.MakeDecorative(this, clickThrough: false);
        HwndSource.FromHwnd(Handle)!.AddHook(StayLayered);
        SetWindowLong(Handle, GWL_EXSTYLE, GetWindowLong(Handle, GWL_EXSTYLE) | WS_EX_LAYERED);
        SetLevel(0);
    }

    /// <summary>WPF toglie questo stile alle finestre che non disegna trasparenti lui: il messaggio non deve arrivargli.</summary>
    private static IntPtr StayLayered(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_STYLECHANGING || (int)wParam != GWL_EXSTYLE) return IntPtr.Zero;
        Marshal.WriteInt32(lParam, 4, Marshal.ReadInt32(lParam, 4) | WS_EX_LAYERED); // lo stile nuovo, dopo quello di prima
        handled = true;
        return IntPtr.Zero;
    }

    private void SetLevel(double level) => SetLayeredWindowAttributes(Handle, 0, (byte)Math.Round(255 * level), 2);

    public void Open(WindowTools.PixelRect area, TimeSpan time)
    {
        WindowTools.Place(this, IntPtr.Zero, area.Left, area.Top, area.Width, area.Height);
        Show();
        // Di nuovo: passando a uno schermo con un altro ingrandimento WPF cambia la misura
        WindowTools.Place(this, IntPtr.Zero, area.Left, area.Top, area.Width, area.Height);
        Fade(Darkness, time);
    }

    public void Conceal(TimeSpan time)
    {
        if (time > TimeSpan.Zero)
        {
            Fade(0, time, Hide);
            return;
        }
        BeginAnimation(LevelProperty, null);
        Hide();
    }

    private void Fade(double to, TimeSpan time, Action? then = null)
    {
        var fade = new DoubleAnimation(to, time);
        bool current = true;
        // Riaprendola a metà, la dissolvenza di prima non deve più nasconderla
        _cancel?.Invoke();
        _cancel = () => current = false;
        fade.Completed += (_, _) => { if (current) then?.Invoke(); };
        BeginAnimation(LevelProperty, fade);
    }

    private Action? _cancel;

    protected override void OnMouseDown(MouseButtonEventArgs e) => Clicked?.Invoke();
}
