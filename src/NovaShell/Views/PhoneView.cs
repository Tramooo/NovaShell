using System.Diagnostics;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NovaShell.Controls;
using NovaShell.Services;

namespace NovaShell.Views;

/// <summary>Il codice da inquadrare con il telefono e, dopo, i file che arrivano. Si riceve solo finché è aperto.</summary>
public sealed class PhoneView : UserControl, IDrawerContent
{
    public const double Depth = 300, FirstLength = 130;
    private const int MaxRows = 5;

    private sealed record Row(PhoneFile File, TextBlock Detail, ProgressBar Bar);

    private readonly StackPanel _body = new();
    private readonly DockPanel _root;
    private readonly DispatcherTimer _timer;
    private readonly List<Row> _rows = new();
    private PhoneReceiver? _receiver;
    private string _shown = "";
    private DateTime _since; // da quando si aspetta il telefono
    private bool _open, _looking;

    public event Action? CloseRequested;
    public event Action? Resized;

    public double NeededHeight { get; private set; } = FirstLength;

    public PhoneView()
    {
        var close = Ui.Button(Ui.Icon("", 11, "SubtleTextBrush"), () => CloseRequested?.Invoke());
        close.Padding = new Thickness(8);
        close.ToolTip = Lang.T("Chiudi e smetti di ricevere", "Close and stop receiving");
        DockPanel.SetDock(close, Dock.Right);
        var title = new DockPanel { Margin = new Thickness(4, 0, 0, 8), Children = { close, Ui.Text(Lang.T("Dal telefono", "From the phone"), 14, bold: true) } };
        DockPanel.SetDock(title, Dock.Top);
        _root = new DockPanel { Margin = new Thickness(14, 8, 10, 10), LastChildFill = false, Children = { title, _body } };
        DockPanel.SetDock(_body, Dock.Top);
        Content = _root;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += (_, _) => Update();
    }

    public void OnOpened()
    {
        _open = true;
        _shown = "";
        Message(Lang.T("Cerco la rete di casa…", "Looking for your home network…"));
        _timer.Interval = TimeSpan.FromMilliseconds(200);
        _timer.Start();
        Look();
    }

    public void OnClosed()
    {
        _open = false;
        _timer.Stop();
        _receiver?.Dispose();
        _receiver = null;
        _rows.Clear();
    }

    /// <summary>Riprova finché la rete non c'è e non è privata: la si può cambiare con il riquadro aperto.</summary>
    private async void Look()
    {
        if (_looking) return;
        _looking = true;
        try
        {
            while (_open && _receiver == null)
            {
                var network = await Task.Run(HomeNetwork.Find);
                if (!_open) return;
                if (network == null) ShowOnce("none", () => Message(Lang.T("Il PC non è collegato a una rete.", "The PC is not connected to a network.")));
                else if (!network.Private) ShowOnce("public", ShowPublic);
                else if (Start(network)) return;
                await Task.Delay(1500);
            }
        }
        finally
        {
            _looking = false;
        }
    }

    private bool Start(HomeNetwork network)
    {
        try
        {
            string[] colors = new[] { "SurfaceBrush", "ContainerBrush", "TextBrush", "SubtleTextBrush", "AccentBrush", "OnAccentBrush" }
                .Select(b => ((SolidColorBrush)FindResource(b)).Color).Select(c => $"#{c.R:X2}{c.G:X2}{c.B:X2}").ToArray();
            _receiver = new PhoneReceiver(network.Address, KnownFolder.Downloads, PhonePage.Build(colors));
        }
        catch (SocketException ex)
        {
            ShowOnce("failed", () =>
            {
                App.Log("Ricezione dal telefono non avviata", ex);
                Message(Lang.T("Windows non permette di ricevere dalla rete.", "Windows does not allow receiving from the network."));
            });
            return false;
        }
        _since = DateTime.UtcNow;
        Update();
        return true;
    }

    private void Update()
    {
        if (_receiver is not { } receiver) return;
        var files = receiver.Files;
        if (!receiver.Paired)
        {
            bool late = DateTime.UtcNow - _since > TimeSpan.FromSeconds(25);
            ShowOnce(late ? "code-late" : "code", () => ShowCode(receiver.Url, late));
            if (DateTime.UtcNow - _since > TimeSpan.FromMinutes(10)) CloseRequested?.Invoke(); // dimenticato aperto
            return;
        }
        ShowOnce($"files {files.Length} {string.Concat(files.TakeLast(MaxRows).Select(f => (int)f.State))}", () => ShowFiles(files));
        foreach (var row in _rows)
        {
            if (row.File.State != PhoneFileState.Receiving) continue;
            row.Bar.Value = row.File.Size > 0 ? (double)row.File.Received / row.File.Size : 1;
            row.Detail.Text = Lang.T($"{Size(row.File.Received)} di {Size(row.File.Size)}", $"{Size(row.File.Received)} of {Size(row.File.Size)}");
        }
    }

    // ---------- Cosa si vede ----------

    private void ShowOnce(string what, Action show)
    {
        if (_shown == what) return;
        _shown = what;
        show();
    }

    private void Fill(params UIElement[] content)
    {
        _body.Children.Clear();
        foreach (var element in content) _body.Children.Add(element);
        _root.Measure(new Size(Depth, double.PositiveInfinity));
        NeededHeight = _root.DesiredSize.Height;
        Resized?.Invoke();
    }

    private static TextBlock Paragraph(string text)
    {
        var block = Ui.Text(text, 12, "SubtleTextBrush");
        block.TextWrapping = TextWrapping.Wrap;
        block.Margin = new Thickness(4, 0, 4, 8);
        return block;
    }

    private void Message(string text) => Fill(Paragraph(text));

    private static Button Choice(string text, Action click)
    {
        var button = Ui.Button(Ui.Text(text, 12), click);
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.Padding = new Thickness(12, 8, 12, 9);
        button.Margin = new Thickness(0, 2, 4, 4);
        button.SetResourceReference(BackgroundProperty, "ContainerHighBrush");
        return button;
    }

    private void ShowPublic() => Fill(
        Paragraph(Lang.T("Windows considera pubblica questa rete, quindi NovaShell non apre la ricezione.", "Windows treats this network as public, so NovaShell will not start receiving.")),
        Paragraph(Lang.T("Se è la rete di casa, apri le impostazioni, entra nelle proprietà della connessione e scegli «Rete privata». Qui il codice compare da solo.",
            "If this is your home network, open the settings, go to the connection's properties and choose “Private network”. The code then appears here by itself.")),
        Choice(Lang.T("Apri le impostazioni di rete", "Open network settings"), () => Open("ms-settings:network-status")));

    private void ShowCode(string url, bool late)
    {
        var parts = new List<UIElement>
        {
            Code(url),
            Paragraph(Lang.T("Inquadralo con la fotocamera del telefono. Deve essere sulla stessa rete del PC.", "Scan it with your phone's camera. The phone must be on the same network as the PC.")),
        };
        if (late)
        {
            parts.Add(Paragraph(Lang.T("La pagina non si apre? Controlla che il telefono usi il Wi-Fi di casa e che il firewall di Windows permetta NovaShell sulle reti private.",
                "The page does not open? Check that the phone uses your home Wi-Fi, and that Windows Firewall allows NovaShell on private networks.")));
            parts.Add(Choice(Lang.T("App permesse dal firewall", "Apps allowed by the firewall"),
                () => Open("control.exe", "/name Microsoft.WindowsFirewall /page pageConfigureApps")));
        }
        Fill(parts.ToArray());
    }

    /// <summary>Nero su bianco con qualsiasi tema: i colori invertiti molti telefoni non li leggono.</summary>
    private static Border Code(string url)
    {
        const int margin = 4, scale = 5;
        var dark = QrCode.Make(url);
        int size = dark.GetLength(0), side = size + 2 * margin;
        var pixels = new byte[side * side];
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                int cx = x - margin, cy = y - margin;
                pixels[y * side + x] = (byte)(cx >= 0 && cy >= 0 && cx < size && cy < size && dark[cx, cy] ? 0 : 255);
            }
        var image = new Image
        {
            Source = BitmapSource.Create(side, side, 96, 96, PixelFormats.Gray8, null, pixels, side),
            Width = side * scale, Height = side * scale, Stretch = Stretch.Fill,
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        return new Border
        {
            Child = image, Background = Brushes.White, CornerRadius = new CornerRadius(14), Padding = new Thickness(4),
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 4, 12),
        };
    }

    private void ShowFiles(PhoneFile[] files)
    {
        _rows.Clear();
        if (files.Length == 0)
        {
            Fill(Card("", Lang.T("Telefono collegato", "Phone connected"), Ui.Text(Lang.T("Scegli cosa inviare dal telefono", "Choose what to send on the phone"), 11, "SubtleTextBrush")));
            return;
        }
        var parts = new List<UIElement>();
        foreach (var file in files.TakeLast(MaxRows).Reverse())
        {
            var detail = Ui.Text(file.State switch
            {
                PhoneFileState.Done => Lang.T($"Salvato · {Size(file.Size)}", $"Saved · {Size(file.Size)}"),
                PhoneFileState.NoSpace => Lang.T("Non c'è abbastanza spazio sul disco", "Not enough space on the disk"),
                PhoneFileState.Failed => Lang.T("Interrotto, non salvato", "Interrupted, not saved"),
                _ => "",
            }, 11, "SubtleTextBrush");
            if (file.State == PhoneFileState.Receiving)
            {
                var bar = new ProgressBar { Maximum = 1, Height = 4, BorderThickness = new Thickness(0), Margin = new Thickness(0, 6, 0, 0) };
                bar.SetResourceReference(ForegroundProperty, "AccentBrush");
                bar.SetResourceReference(BackgroundProperty, "OutlineBrush");
                _rows.Add(new Row(file, detail, bar));
                parts.Add(Card("", file.Name, detail, bar));
            }
            else
            {
                string name = file.Path != null ? System.IO.Path.GetFileName(file.Path) : file.Name;
                parts.Add(Card(file.State == PhoneFileState.Done ? "" : "", name, detail));
            }
        }
        if (files.Length > MaxRows) parts.Add(Paragraph(Lang.T($"e altri {files.Length - MaxRows} prima", $"and {files.Length - MaxRows} earlier")));
        if (files.LastOrDefault(f => f.State == PhoneFileState.Done) is { Path: { } last })
            parts.Add(Choice(Lang.T("Apri la cartella Download", "Open the Downloads folder"), () => ShowInFolder(last)));
        Fill(parts.ToArray());
    }

    private static Border Card(string glyph, string name, params UIElement[] below)
    {
        var icon = Ui.Icon(glyph, 16);
        icon.Margin = new Thickness(0, 0, 12, 0);
        DockPanel.SetDock(icon, Dock.Left);
        var title = Ui.Text(name, 13);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.ToolTip = name;
        var text = new StackPanel { Children = { title } };
        foreach (var element in below) text.Children.Add(element);
        var card = Ui.Card(new DockPanel { Children = { icon, text } }, new Thickness(12, 8, 12, 9), 14);
        card.Margin = new Thickness(0, 0, 4, 6);
        return card;
    }

    private static string Size(long bytes) => bytes switch
    {
        < 1 << 20 => $"{Math.Ceiling(bytes / 1024.0).ToString("0", Lang.Culture)} KB",
        < 1 << 30 => $"{(bytes / 1048576.0).ToString("0.0", Lang.Culture)} MB",
        _ => $"{(bytes / 1073741824.0).ToString("0.00", Lang.Culture)} GB",
    };

    private static void ShowInFolder(string path)
    {
        if (Config.Current.OwnFiles) Files.FilesClient.OpenInBackground(System.IO.Path.GetDirectoryName(path), path);
        else Files.WindowsExplorer.Open(null, path);
    }

    private static void Open(string target, string arguments = "")
    {
        try
        {
            Process.Start(new ProcessStartInfo(target, arguments) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            App.Log($"Non aperto: {target}", ex);
        }
    }
}
