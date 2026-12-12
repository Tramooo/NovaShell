using System.Globalization;
using System.Windows.Markup;

namespace NovaShell.Services;

/// <summary>La lingua dell'interfaccia: italiano o inglese. Ogni testo sta accanto alla sua traduzione, dove si usa.</summary>
public static class Lang
{
    /// <summary>Scelta nelle impostazioni; se manca, italiano solo quando Windows è in italiano.</summary>
    public static bool IsItalian => Config.Current.Language switch
    {
        "it" => true,
        "en" => false,
        _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "it",
    };

    /// <summary>Per date e numeri: quella di Windows, se è nella stessa lingua dell'interfaccia.</summary>
    public static CultureInfo Culture
    {
        get
        {
            var windows = CultureInfo.CurrentCulture;
            if (windows.TwoLetterISOLanguageName == (IsItalian ? "it" : "en")) return windows;
            return CultureInfo.GetCultureInfo(IsItalian ? "it-IT" : "en-GB");
        }
    }

    public static string T(string italian, string english) => IsItalian ? italian : english;
}

/// <summary>Lo stesso per XAML: <c>{l:Loc 'Blocca', 'Lock'}</c>.</summary>
public sealed class LocExtension(string italian, string english) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => Lang.T(italian, english);
}
