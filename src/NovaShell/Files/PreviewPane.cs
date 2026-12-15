using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NovaShell.Controls;
using NovaShell.Services;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace NovaShell.Files;

/// <summary>Cosa c'è nel file scelto, senza aprirlo. Tutto si legge a parte, e cambiando file ci si ferma.</summary>
internal sealed class PreviewPane : DockPanel
{
    private const int LongestText = 256 * 1024, MostPages = 40;

    private readonly Border _stage = new() { CornerRadius = new CornerRadius(14) };
    private readonly StackPanel _details = new() { Margin = new Thickness(4, 14, 4, 0) };
    private CancellationTokenSource _cancel = new();
    private MediaElement? _player;
    private TextBlock? _weight; // solo se fra le voci scelte ci sono cartelle

    public PreviewPane()
    {
        Margin = new Thickness(14, 4, 14, 8);
        _stage.SetResourceReference(Border.BackgroundProperty, "ContainerBrush");
        SetDock(_details, Dock.Bottom);
        Children.Add(_details);
        Children.Add(_stage);
        // Gli angoli tondi valgono anche per ciò che c'è dentro
        _stage.SizeChanged += (_, e) => _stage.Clip = new RectangleGeometry(new Rect(e.NewSize), 14, 14);
    }

    public void Stop()
    {
        _cancel.Cancel();
        _player?.Close();
        _player = null;
    }

    /// <summary>Chiude tutto, così il file si può spostare o eliminare.</summary>
    public void Clear()
    {
        Stop();
        (_stage.Child as PreviewMosaic)?.Retire();
        _stage.Child = null;
        _details.Children.Clear();
    }

    public async void Show(IReadOnlyList<FileItem> items)
    {
        Stop();
        var cancel = _cancel = new CancellationTokenSource();
        _details.Children.Clear();
        _weight = null;
        if (items.Count != 1)
        {
            long size = items.Where(i => !i.IsFolder).Sum(i => i.Size);
            if (_stage.Child is not PreviewMosaic mosaic) SetStage(mosaic = new PreviewMosaic());
            mosaic.Show(items);
            Title(Lang.T($"{items.Count} elementi", $"{items.Count} items"));
            if (items.Any(i => i.IsFolder && !i.IsOnlineOnly)) _weight = Detail(Counting);
            else if (size > 0) Detail(FileIcons.SizeText(size));
            return;
        }

        var item = items[0];
        var kind = FileIcons.KindOf(item);
        SetStage(Glyph(FileIcons.Glyph(kind), 60));
        Title(item.Name);
        Detail(item.IsFolder ? FileIcons.TypeName(item) : $"{FileIcons.TypeName(item)} · {FileIcons.SizeText(item.Size)}");
        if (item.IsFolder && !item.IsOnlineOnly) _weight = Detail(Counting);
        Detail(item.Modified.ToString("d MMMM yyyy, HH:mm", Lang.Culture));
        if (item.IsOnlineOnly)
        {
            Detail(Lang.T("Solo online: aprendolo si scarica", "Online only: opening it downloads it"));
            return;
        }
        try
        {
            // Scorrendo in fretta l'elenco non si carica ogni file
            await Task.Delay(90, cancel.Token);
            await Load(item, kind, cancel.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // Un file rovinato o di un altro formato: resta il simbolo. Il nome nel registro non ci va
            if (!cancel.IsCancellationRequested) App.Log($"Anteprima non riuscita ({item.Extension}): {ex.GetType().Name} {ex.HResult:X8}");
        }
    }

    private async Task Load(FileItem item, FileKind kind, CancellationToken cancel)
    {
        switch (kind)
        {
            case FileKind.Image:
                var sizes = Task.Run(() => PixelsOf(item.Path), cancel);
                if (await Picture(item, 1024, cancel) is { } image) SetStage(Fitted(image));
                if (await sizes is { } pixels && !cancel.IsCancellationRequested) Detail($"{pixels.width} × {pixels.height}");
                break;
            case FileKind.Video:
                var cover = await Picture(item, 512, cancel);
                SetStage(Playable(item, cover == null ? Glyph(FileIcons.Glyph(kind), 60) : Fitted(cover)));
                break;
            case FileKind.Audio:
                SetStage(Playable(item, Glyph(FileIcons.Glyph(kind), 60)));
                break;
            case FileKind.Program:
                if (await Picture(item, 64, cancel) is { } icon) SetStage(new Image { Source = icon, Width = 72, Height = 72 });
                break;
            case FileKind.Text:
                var text = await Task.Run(() => TextOf(item.Path), cancel);
                cancel.ThrowIfCancellationRequested();
                if (text != null) SetStage(Readable(text));
                break;
            case FileKind.Pdf:
                await ShowPdf(item, cancel);
                break;
        }
    }

    private static async Task<ImageSource?> Picture(FileItem item, int size, CancellationToken cancel)
    {
        var done = new TaskCompletionSource<ImageSource?>();
        using var stop = cancel.Register(() => done.TrySetCanceled());
        FileIcons.Load(item, size, picture => done.TrySetResult(picture), () => !cancel.IsCancellationRequested);
        return await done.Task;
    }

    private static (int width, int height)? PixelsOf(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            return (frame.PixelWidth, frame.PixelHeight);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>Null se dentro non c'è testo, qualunque cosa dica il nome.</summary>
    private static string? TextOf(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[Math.Min(stream.Length, LongestText)];
        int read = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        bool utf16 = read >= 2 && (bytes[0], bytes[1]) is (0xFF, 0xFE) or (0xFE, 0xFF);
        if (!utf16 && Array.IndexOf(bytes, (byte)0, 0, read) >= 0) return null;
        string text;
        try
        {
            // L'ultima lettera può essere tagliata a metà: si toglie, o sembrerebbe un file non UTF-8
            int end = read;
            if (!utf16 && read < stream.Length)
                while (end > 0 && end > read - 4 && (bytes[end - 1] & 0x80) != 0) end--;
            using var reader = new StreamReader(new MemoryStream(bytes, 0, end), new UTF8Encoding(false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: true);
            text = reader.ReadToEnd();
        }
        catch (DecoderFallbackException)
        {
            text = Encoding.Latin1.GetString(bytes, 0, read);
        }
        return read < stream.Length ? text + "\n…" : text;
    }

    private async Task ShowPdf(FileItem item, CancellationToken cancel)
    {
        var file = await StorageFile.GetFileFromPathAsync(item.Path).AsTask(cancel);
        var document = await PdfDocument.LoadFromFileAsync(file).AsTask(cancel);
        Detail(document.PageCount == 1 ? Lang.T("1 pagina", "1 page") : Lang.T($"{document.PageCount} pagine", $"{document.PageCount} pages"));

        var pages = new StackPanel();
        var scroll = Scrolling(pages);
        uint next = 0;
        bool busy = false;
        async Task More()
        {
            if (busy) return;
            busy = true;
            try
            {
                // Una pagina oltre quelle in vista, poi si aspetta che chi guarda scorra
                while (next < Math.Min(document.PageCount, MostPages) && scroll.VerticalOffset + scroll.ViewportHeight * 2 + 1 >= scroll.ExtentHeight)
                {
                    cancel.ThrowIfCancellationRequested();
                    using var page = document.GetPage(next++);
                    using var rendered = new InMemoryRandomAccessStream();
                    await page.RenderToStreamAsync(rendered, new PdfPageRenderOptions { DestinationWidth = 620 }).AsTask(cancel);
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = rendered.AsStream();
                    image.EndInit();
                    image.Freeze();
                    pages.Children.Add(new Image { Source = image, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 0, 6) });
                    if (next == 1) SetStage(scroll);
                    scroll.UpdateLayout();
                }
            }
            finally
            {
                busy = false;
            }
        }
        scroll.ScrollChanged += async (_, _) =>
        {
            try
            {
                if (next > 0) await More();
            }
            catch (Exception ex)
            {
                if (ex is not OperationCanceledException) App.Log("Pagina non disegnata: " + ex.GetType().Name);
            }
        };
        await More();
    }

    private ScrollViewer Scrolling(UIElement content)
    {
        var scroll = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        scroll.Resources.Add(typeof(ScrollBar), new Style(typeof(ScrollBar), (Style)FindResource("SlimScrollBar")));
        return scroll;
    }

    private TextBox Readable(string text)
    {
        var box = new TextBox
        {
            Text = text, IsReadOnly = true, FontSize = 11.5, FontFamily = new FontFamily("Cascadia Mono, Consolas"), BorderThickness = new Thickness(0),
            Background = Brushes.Transparent, Padding = new Thickness(10), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsUndoEnabled = false,
            TextWrapping = text.Length < 60000 ? TextWrapping.Wrap : TextWrapping.NoWrap, // andare a capo su testi lunghi è lento
        };
        box.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        box.SetResourceReference(TextBoxBase.SelectionBrushProperty, "AccentBrush");
        box.Resources.Add(typeof(ScrollBar), new Style(typeof(ScrollBar), (Style)FindResource("SlimScrollBar")));
        return box;
    }

    private static Image Fitted(ImageSource image) => new() { Source = image, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both };

    private static TextBlock Glyph(string glyph, double size) => Ui.Icon(glyph, size);

    /// <summary>Copertina con il pulsante per partire: niente suona da solo.</summary>
    private Grid Playable(FileItem item, UIElement cover)
    {
        var grid = new Grid { Children = { cover }, Background = Brushes.Transparent };
        var icon = Ui.Icon("", 18, "OnAccentBrush");
        var play = Ui.Button(icon, () => { });
        (play.Width, play.Height) = (48, 48);
        play.Padding = new Thickness(0);
        play.VerticalAlignment = VerticalAlignment.Bottom;
        play.HorizontalAlignment = HorizontalAlignment.Center;
        play.Margin = new Thickness(0, 0, 0, 12);
        play.Focusable = false;
        play.SetResourceReference(Control.BackgroundProperty, "AccentBrush");
        bool playing = false;
        play.Click += (_, _) =>
        {
            if (_player == null)
            {
                var player = _player = new MediaElement { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, Stretch = Stretch.Uniform, Source = new Uri(item.Path) };
                player.MediaOpened += (_, _) => { if (player.HasVideo) cover.Visibility = Visibility.Hidden; };
                player.MediaEnded += (_, _) =>
                {
                    player.Stop();
                    playing = false;
                    icon.Text = "";
                };
                player.MediaFailed += (_, _) =>
                {
                    play.Visibility = Visibility.Collapsed;
                    Detail(Lang.T("Formato non riproducibile qui", "This format can't be played here"));
                };
                grid.Children.Insert(1, player);
            }
            playing = !playing;
            if (playing) _player.Play();
            else _player.Pause();
            icon.Text = playing ? "" : "";
        };
        grid.Children.Add(play);
        return grid;
    }

    private void SetStage(UIElement content)
    {
        (_stage.Child as PreviewMosaic)?.Retire();
        _stage.Child = content;
        content.RenderTransformOrigin = new Point(0.5, 0.5);
        var scale = new ScaleTransform();
        content.RenderTransform = scale;
        Motion.To(scale, ScaleTransform.ScaleXProperty, 1, 260, Motion.Pop, from: 0.94);
        Motion.To(scale, ScaleTransform.ScaleYProperty, 1, 260, Motion.Pop, from: 0.94);
        Motion.To(content, OpacityProperty, 1, 130, from: 0);
    }

    private void Title(string text)
    {
        var block = Ui.Text(text, 13.5, bold: true);
        block.TextWrapping = TextWrapping.Wrap;
        block.MaxHeight = 58;
        block.TextTrimming = TextTrimming.CharacterEllipsis;
        block.Margin = new Thickness(0, 0, 0, 4);
        _details.Children.Add(block);
    }

    private static string Counting => Lang.T("Conto il peso…", "Measuring…");

    /// <summary>Quanto pesa ciò che è scelto, cartelle comprese.</summary>
    public void ShowWeight(FolderSize size, bool counting)
    {
        if (_weight == null) return;
        string files = size.Files == 1 ? "1 file" : Lang.T($"{size.Files:N0} file", $"{size.Files:N0} files");
        string folders = size.Folders == 1 ? Lang.T("1 cartella", "1 folder") : Lang.T($"{size.Folders:N0} cartelle", $"{size.Folders:N0} folders");
        _weight.Text = size.Files + size.Folders == 0 ? counting ? Counting : size.Skipped > 0 ? Lang.T("Peso non leggibile", "Size can't be read") : Lang.T("Vuota", "Empty")
            : $"{FileIcons.SizeText(size.Bytes)}{(counting ? "…" : "")}\n{files}{(size.Folders > 0 ? ", " + folders : "")}";
        if (size.Skipped > 0 && size.Files + size.Folders > 0) _weight.Text += "\n" + Lang.T($"{size.Skipped:N0} senza permesso, non contate", $"{size.Skipped:N0} without permission, not counted");
    }

    private TextBlock Detail(string text)
    {
        var block = Ui.Text(text, 11.5, "SubtleTextBrush");
        block.TextWrapping = TextWrapping.Wrap;
        block.Margin = new Thickness(0, 3, 0, 0);
        _details.Children.Add(block);
        return block;
    }
}
