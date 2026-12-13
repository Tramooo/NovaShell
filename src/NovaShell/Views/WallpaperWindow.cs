using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ManagedShell.AppBar;
using NovaShell.Services;

namespace NovaShell.Views;

/// <summary>Lo sfondo di uno schermo, sempre dietro a tutte le finestre. Usato solo senza explorer.</summary>
public sealed class WallpaperWindow : Window
{
    private readonly AppBarScreen _screen;
    private readonly WallpaperService _wallpaper;
    private readonly Image _image = new() { Stretch = Stretch.UniformToFill };

    public WallpaperWindow(AppBarScreen screen, WallpaperService wallpaper)
    {
        _screen = screen;
        _wallpaper = wallpaper;

        Title = "NovaShell Sfondo";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SetResourceReference(BackgroundProperty, "SurfaceBrush");
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        _image.HorizontalAlignment = HorizontalAlignment.Center;
        _image.VerticalAlignment = VerticalAlignment.Center;
        Content = _image;

        var choose = new MenuItem { Header = Lang.T("Cambia sfondo…", "Change wallpaper…") };
        choose.Click += (_, _) => _wallpaper.Choose();
        ContextMenu = new ContextMenu { Items = { choose } };

        _wallpaper.Changed += LoadImage;
        LoadImage();
    }

    private void LoadImage()
    {
        _image.Source = null;
        if (_wallpaper.CurrentPath is not { } path) return;
        try
        {
            _image.Source = ImageLoader.Load(path, _screen.Bounds.Width);
        }
        catch (Exception ex)
        {
            App.Log($"Sfondo non caricato: {path}", ex);
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WindowTools.MakeDecorative(this, clickThrough: false);
        WindowTools.KeepAtBottom(this);
        SendToBack();
    }

    /// <summary>Dietro anche all'orologio.</summary>
    public void SendToBack()
    {
        var bounds = _screen.Bounds;
        WindowTools.Place(this, WindowTools.Bottom, bounds.Left, bounds.Top, bounds.Width, bounds.Height);
    }

    protected override void OnClosed(EventArgs e)
    {
        _wallpaper.Changed -= LoadImage;
        base.OnClosed(e);
    }
}
