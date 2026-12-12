using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using ManagedShell.AppBar;
using NovaShell.Services;

namespace NovaShell.Views;

/// <summary>Lo sfondo di uno schermo, sempre dietro a tutte le finestre. Usato solo senza explorer.</summary>
public sealed class WallpaperWindow : Window
{
    private const int WM_WINDOWPOSCHANGING = 0x46;
    private const uint SWP_NOZORDER = 0x4;

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPos
    {
        public IntPtr Handle, InsertAfter;
        public int X, Y, Width, Height;
        public uint Flags;
    }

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
        HwndSource.FromHwnd(WindowTools.HandleOf(this))!.AddHook(KeepAtBottom);

        var bounds = _screen.Bounds;
        WindowTools.Place(this, WindowTools.Bottom, bounds.Left, bounds.Top, bounds.Width, bounds.Height);
    }

    private static IntPtr KeepAtBottom(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_WINDOWPOSCHANGING)
        {
            var pos = Marshal.PtrToStructure<WindowPos>(lParam);
            pos.InsertAfter = WindowTools.Bottom;
            pos.Flags &= ~SWP_NOZORDER;
            Marshal.StructureToPtr(pos, lParam, false);
        }
        return IntPtr.Zero;
    }

    protected override void OnClosed(EventArgs e)
    {
        _wallpaper.Changed -= LoadImage;
        base.OnClosed(e);
    }
}
