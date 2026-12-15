using System.IO;
using System.Windows;
using System.Windows.Controls;
using NovaShell.Controls;
using NovaShell.Services;

namespace NovaShell.Files;

/// <summary>Dice quale programma tiene occupato un file e come rimediare. Non chiude mai niente al posto di chi guarda.</summary>
internal sealed class LockCard : DockPanel
{
    public const double Room = 104;

    private readonly TextBlock _title = Ui.Text("", 13, bold: true), _text = Ui.Text("", 12, "SubtleTextBrush");
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };

    public LockCard()
    {
        Margin = new Thickness(6, 8, 6, 8);
        var close = FilesWindow.Tool("", Lang.T("Chiudi (Esc)", "Close (Esc)"), () => Closed?.Invoke(), 10);
        close.VerticalAlignment = VerticalAlignment.Top;
        SetDock(close, Dock.Right);
        var icon = Ui.Icon("", 20);
        icon.Margin = new Thickness(6, 0, 16, 0);
        SetDock(icon, Dock.Left);
        _title.TextTrimming = _text.TextTrimming = TextTrimming.CharacterEllipsis;
        _text.Margin = new Thickness(0, 3, 0, 0);
        Children.Add(close);
        Children.Add(icon);
        Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _title, _text, _buttons } });
    }

    public event Action? Closed;

    public void Show(string file, IReadOnlyList<FileUser> users, Action? retry, Action? skip)
    {
        string name = Path.GetFileName(file);
        _title.Text = Lang.T($"«{name}» è in uso", $"“{name}” is in use");
        _title.ToolTip = file;
        string who = string.Join(", ", users.Take(3).Select(u => u.Name)) + (users.Count > 3 ? "…" : "");
        _text.Text = users.Count == 0 ? Lang.T("Windows non dice da quale programma", "Windows doesn't say by which program")
            : users.All(u => u.IsUs) ? Lang.T("Lo sta usando un'anteprima di NovaShell", "A NovaShell preview is using it")
            : Lang.T($"Aperto in {who}", $"Open in {who}");
        _text.ToolTip = who.Length > 0 ? who : null;

        _buttons.Children.Clear();
        void Add(string text, Action action, bool main = false)
        {
            var label = Ui.Text(text, 12, main ? "OnAccentBrush" : "TextBrush");
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.MaxWidth = 170;
            var button = Ui.Button(label, action);
            button.Padding = new Thickness(14, 6, 14, 6);
            button.Margin = new Thickness(0, 0, 8, 0);
            button.Focusable = false;
            button.SetResourceReference(Control.BackgroundProperty, main ? "AccentBrush" : "ContainerHighBrush");
            _buttons.Children.Add(button);
        }
        var (user, window) = users.Where(u => !u.IsUs).Select(u => (u, ProgramWindow.Of(u.Process))).FirstOrDefault(u => u.Item2 != IntPtr.Zero);
        if (user != null) Add(Lang.T($"Vai a {user.Name}", $"Go to {user.Name}"), () => ProgramWindow.Show(window), main: true);
        if (retry != null) Add(Lang.T("Riprova", "Try again"), () => { Closed?.Invoke(); retry(); }, main: user == null);
        if (skip != null) Add(Lang.T("Salta i file in uso", "Skip files in use"), () => { Closed?.Invoke(); skip(); });
        _buttons.Visibility = _buttons.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
