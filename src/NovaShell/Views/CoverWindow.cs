using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ManagedShell.AppBar;
using NovaShell.Services;

namespace NovaShell.Views;

/// <summary>Lo sfondo davanti a tutto, finché explorer e NovaShell non sono pronti.</summary>
public sealed class CoverWindow : Window
{
    private readonly AppBarScreen _screen;

    public CoverWindow(AppBarScreen screen, string? wallpaper)
    {
        _screen = screen;
        Title = "NovaShell Avvio";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true; // per la dissolvenza
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SetResourceReference(BackgroundProperty, "SurfaceBrush");
        if (wallpaper == null) return;
        try
        {
            var image = ImageLoader.Load(wallpaper, screen.Bounds.Width);
            var brush = new ImageBrush(image) { Viewbox = Visible(image.Width / image.Height, (double)screen.Bounds.Width / screen.Bounds.Height), Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
            Content = new Border { Background = brush };
        }
        catch (Exception ex)
        {
            App.Log($"Sfondo non caricato: {wallpaper}", ex);
        }
    }

    /// <summary>
    /// La parte di immagine che Windows mostra riempiendo lo schermo: al centro in orizzontale, ma in verticale
    /// taglia un terzo sopra e due sotto. Dev'essere uguale, o togliendo la copertura lo sfondo farebbe un salto.
    /// </summary>
    private static Rect Visible(double image, double screen)
    {
        double width = Math.Min(1, screen / image), height = Math.Min(1, image / screen);
        return new Rect((1 - width) / 2, (1 - height) / 3, width, height);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WindowTools.MakeDecorative(this, clickThrough: false);
        Raise();
    }

    /// <summary>Davanti anche a barra e cornice, che sono in primo piano come lei.</summary>
    public void Raise()
    {
        var bounds = _screen.Bounds;
        WindowTools.Place(this, WindowTools.Topmost, bounds.Left, bounds.Top, bounds.Width, bounds.Height);
    }

    public void FadeOut()
    {
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(350));
        fade.Completed += (_, _) => Close();
        BeginAnimation(OpacityProperty, fade);
    }
}
