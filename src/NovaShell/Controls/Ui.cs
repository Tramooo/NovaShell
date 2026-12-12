using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NovaShell.Controls;

/// <summary>Piccoli aiuti per costruire interfacce da codice con i colori del tema.</summary>
public static class Ui
{
    public static TextBlock Text(string text, double size = 13, string brush = "TextBrush", bool bold = false)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return block;
    }

    public static TextBlock Icon(string glyph, double size = 16, string brush = "AccentBrush")
    {
        var block = Text(glyph, size, brush);
        block.FontFamily = (FontFamily)Application.Current.FindResource("IconFont");
        block.HorizontalAlignment = HorizontalAlignment.Center;
        return block;
    }

    public static Border Card(UIElement child, Thickness padding, double radius = 16, string brush = "ContainerBrush")
    {
        var card = new Border { Child = child, Padding = padding, CornerRadius = new CornerRadius(radius) };
        card.SetResourceReference(Border.BackgroundProperty, brush);
        return card;
    }

    public static Button Button(object content, Action click, string style = "PanelButton")
    {
        var button = new Button { Content = content, Style = (Style)Application.Current.FindResource(style) };
        button.Click += (_, _) => click();
        return button;
    }
}
