using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NovaShell.Controls;
using NovaShell.Services;

namespace NovaShell.Views;

public partial class DashboardView : UserControl, IDrawerContent
{
    public const double Length = 720, Depth = 320;

    private static CultureInfo Culture => Lang.Culture;

    private readonly MediaService _media = new();
    private readonly SystemStats _stats = new();
    private readonly SoundSpectrum _spectrum = new();
    private readonly DispatcherTimer _timer;
    private DateTime _month;
    private bool _readingMedia, _open;

    public event Action? CloseRequested { add { } remove { } }

    public DashboardView()
    {
        InitializeComponent();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Refresh();
        BuildDayNames();
    }

    public void OnOpened()
    {
        _open = true;
        Config.Changed += ShapeCover;
        ShapeCover();
        _month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        BuildMonth();
        _stats.Cpu(); // punto di partenza: la prima lettura utile arriva al giro dopo
        CpuText.Text = "–";
        Refresh(first: true);
        _timer.Start();
    }

    public void OnClosed()
    {
        _open = false;
        Config.Changed -= ShapeCover;
        _timer.Stop();
        FollowSound(false);
    }

    private void Refresh(bool first = false)
    {
        if (!first)
        {
            double cpu = _stats.Cpu();
            CpuRing.AnimateTo(cpu);
            CpuText.Text = cpu.ToString("P0", Culture);
        }
        ShowShare(RamRing, RamText, RamCell, Lang.T("Memoria", "Memory"), SystemStats.MemoryBytes());
        if (first) ShowShare(DiskRing, DiskText, DiskCell, Lang.T("Disco di sistema", "System disk"), SystemStats.DiskBytes());
        _ = RefreshMedia();
    }

    private static void ShowShare(Ring ring, TextBlock text, FrameworkElement cell, string name, (double used, double total) size)
    {
        const double gb = 1024 * 1024 * 1024;
        double share = size.used / size.total;
        ring.AnimateTo(share);
        text.Text = share.ToString("P0", Culture);
        cell.ToolTip = $"{name}: {(size.used / gb).ToString("0.#", Culture)} {Lang.T("di", "of")} {(size.total / gb).ToString("0.#", Culture)} GB";
    }

    // ---------- Calendario ----------

    private void BuildDayNames()
    {
        var format = Culture.DateTimeFormat;
        for (int i = 0; i < 7; i++)
        {
            var label = new TextBlock
            {
                Text = format.ShortestDayNames[((int)format.FirstDayOfWeek + i) % 7],
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "SubtleTextBrush");
            DayNames.Children.Add(label);
        }
    }

    private void BuildMonth()
    {
        string title = _month.ToString("Y", Culture);
        MonthName.Text = char.ToUpper(title[0], Culture) + title[1..];

        int before = ((int)_month.DayOfWeek - (int)Culture.DateTimeFormat.FirstDayOfWeek + 7) % 7;
        var day = _month.AddDays(-before);

        Days.Children.Clear();
        for (int i = 0; i < 42; i++, day = day.AddDays(1))
        {
            bool today = day == DateTime.Today;
            var number = new TextBlock
            {
                Text = day.Day.ToString(Culture),
                FontSize = 12,
                FontWeight = today ? FontWeights.Bold : FontWeights.Normal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            number.SetResourceReference(TextBlock.ForegroundProperty,
                today ? "OnAccentBrush" : day.Month == _month.Month ? "TextBrush" : "OutlineBrush");

            var cell = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Child = number };
            if (today) cell.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            Days.Children.Add(cell);
        }
    }

    private void PreviousMonth_Click(object sender, RoutedEventArgs e) => MoveMonth(-1);
    private void NextMonth_Click(object sender, RoutedEventArgs e) => MoveMonth(+1);

    private void MoveMonth(int months)
    {
        _month = _month.AddMonths(months);
        BuildMonth();
    }

    // ---------- Musica ----------

    private async Task RefreshMedia()
    {
        if (_readingMedia) return;
        _readingMedia = true;
        var info = await _media.ReadAsync();
        _readingMedia = false;

        Media.Visibility = info != null ? Visibility.Visible : Visibility.Collapsed;
        NoMedia.Visibility = info == null ? Visibility.Visible : Visibility.Collapsed;
        FollowSound(info is { IsPlaying: true });
        if (info == null) return;

        SongTitle.Text = info.Title;
        Artist.Text = info.Artist;
        PlayIcon.Text = info.IsPlaying ? "" : "";
        CoverImage.ImageSource = info.Cover;
        NoCover.Visibility = info.Cover == null ? Visibility.Visible : Visibility.Collapsed;

        // Le dirette non hanno una durata
        ProgressTrack.Visibility = info.Duration > TimeSpan.Zero ? Visibility.Visible : Visibility.Hidden;
        if (info.Duration > TimeSpan.Zero) ProgressFill.Width = ProgressTrack.ActualWidth * (info.Position / info.Duration);
    }

    /// <summary>L'audio si legge solo con la dashboard aperta e un brano in riproduzione.</summary>
    private void FollowSound(bool playing)
    {
        if (playing && _open && Config.Current.MusicBars)
        {
            _spectrum.Start();
            Sound.Start(SoundSpectrum.Bands, _spectrum.Read);
        }
        else
        {
            Sound.Stop();
            _spectrum.Stop();
        }
    }

    /// <summary>Tonda e più piccola quando ha le barre attorno.</summary>
    private void ShapeCover()
    {
        bool bars = Config.Current.MusicBars;
        double size = bars ? 92 : 110;
        Sound.Inner = size / 2 + 6;
        Sound.Visibility = bars ? Visibility.Visible : Visibility.Collapsed;
        foreach (var cover in new[] { Cover, NoCover })
        {
            (cover.Width, cover.Height) = (size, size);
            cover.CornerRadius = new CornerRadius(bars ? size / 2 : 16);
        }
        if (!bars) FollowSound(false);
    }

    private async void Play_Click(object sender, RoutedEventArgs e)
    {
        await _media.TogglePlay();
        await RefreshMedia();
    }

    private async void Next_Click(object sender, RoutedEventArgs e)
    {
        await _media.Next();
        await RefreshMedia();
    }

    private async void Previous_Click(object sender, RoutedEventArgs e)
    {
        await _media.Previous();
        await RefreshMedia();
    }
}
