using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using NovaShell.Controls;
using NovaShell.Services;

namespace NovaShell.Views;

/// <summary>Orologio grande sullo sfondo, dietro a tutte le finestre. I clic passano al desktop.</summary>
public sealed class DesktopClock : Window
{
    private const double Distance = 44;

    private readonly ScreenFrame _frame;
    private readonly TextBlock _time, _date;
    private readonly StackPanel _content;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    public DesktopClock(ScreenFrame frame)
    {
        _frame = frame;
        Title = "NovaShell Orologio";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        IsHitTestVisible = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        (Left, Top, Width, Height) = (-32000, -32000, 10, 10); // finché non ha un posto

        _time = Ui.Text("", 104, "AccentBrush", bold: true);
        _date = Ui.Text("", 24, "TextBrush");
        _time.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        _time.LineHeight = 112;
        _time.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        _date.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        _date.Margin = new Thickness(6, 0, 6, 0);
        _content = new StackPanel
        {
            Margin = new Thickness(24), // spazio per l'ombra
            Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 2, Opacity = 0.65 }, // leggibile anche su uno sfondo chiaro
            Children = { _time, _date },
        };
        Content = _content;

        _timer.Tick += (_, _) => Refresh();
        Config.Changed += Apply;
        Tiling.WindowManager.Reappeared += SendToBack;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WindowTools.MakeDecorative(this, clickThrough: true);
        WindowTools.KeepAtBottom(this);
    }

    /// <summary>Segue le impostazioni e la misura dello schermo.</summary>
    public void Apply()
    {
        if (!Config.Current.DesktopClock)
        {
            _timer.Stop();
            Hide();
            return;
        }
        if (!IsVisible) Show();
        _timer.Start();
        Refresh(force: true);
    }

    private void Refresh(bool force = false)
    {
        var now = DateTime.Now;
        string time = now.ToString("HH:mm", Lang.Culture), date = now.ToString("dddd d MMMM", Lang.Culture);
        if (!force && time == _time.Text && date == _date.Text) return;
        (_time.Text, _date.Text) = (time, date);
        Place();
    }

    private void Place()
    {
        var place = Config.Current.ClockPlace;
        var align = place switch
        {
            ClockPlace.Center => HorizontalAlignment.Center,
            ClockPlace.BottomLeft => HorizontalAlignment.Left,
            _ => HorizontalAlignment.Right,
        };
        (_time.HorizontalAlignment, _date.HorizontalAlignment) = (align, align);

        _content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double scale = _frame.Scale;
        int width = (int)Math.Ceiling(_content.DesiredSize.Width * scale), height = (int)Math.Ceiling(_content.DesiredSize.Height * scale);
        int gap = (int)((Distance - _content.Margin.Left) * scale);
        var inner = _frame.InnerBounds;
        int x = align switch
        {
            HorizontalAlignment.Center => inner.Left + (inner.Width - width) / 2,
            HorizontalAlignment.Left => inner.Left + gap,
            _ => inner.Right - gap - width,
        };
        int y = place switch
        {
            ClockPlace.Center => inner.Top + (inner.Height - height) / 2,
            ClockPlace.TopRight => inner.Top + gap,
            _ => inner.Bottom - gap - height,
        };
        WindowTools.Place(this, WindowTools.Bottom, x, y, width, height);
        App.Instance.SendWallpaperToBack();
    }

    /// <summary>Dietro a tutte le finestre, ma davanti allo sfondo.</summary>
    private void SendToBack()
    {
        if (IsVisible) Place();
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        Config.Changed -= Apply;
        Tiling.WindowManager.Reappeared -= SendToBack;
        base.OnClosed(e);
    }
}
