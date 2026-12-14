using System.Globalization;

namespace NovaShell.Services;

/// <summary>I conti del launcher: + − × ÷ ^, parentesi e percentuali. Virgola e punto valgono entrambi come decimali.</summary>
public sealed class Calculator
{
    private readonly string _text;
    private int _at;
    private bool _hasOperation;

    private Calculator(string text) => _text = text;

    /// <summary>Il risultato, da mostrare e da copiare; null se il testo non è un conto finito.</summary>
    public static string? Solve(string text)
    {
        text = text.Trim().TrimStart('=');
        if (text.Length is 0 or > 200) return null;
        try
        {
            var calculator = new Calculator(text);
            var (value, percent) = calculator.Sum();
            if (calculator.Peek() != '\0' || !calculator._hasOperation) return null;
            return Format(percent ? value / 100 : value);
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or DivideByZeroException)
        {
            return null;
        }
    }

    private static string Format(decimal value)
    {
        // Le cifre in più di 1/3 non servono; i numeri grandi invece restano interi
        string text = value.ToString(Math.Abs(value) < 1e11m ? "G12" : "G28", CultureInfo.InvariantCulture);
        if (text.Contains('E')) text = decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
        return text.Replace(".", Lang.Culture.NumberFormat.NumberDecimalSeparator);
    }

    private char Peek()
    {
        while (_at < _text.Length && char.IsWhiteSpace(_text[_at])) _at++;
        return _at < _text.Length ? _text[_at] : '\0';
    }

    private bool Take(string symbols, out char symbol)
    {
        symbol = Peek();
        if (symbol == '\0' || !symbols.Contains(symbol)) return false;
        _at++;
        return true;
    }

    // Ogni passo dice anche se il valore è una percentuale ancora da applicare: in 200+10% conta come il 10% di 200

    private (decimal value, bool percent) Sum()
    {
        var left = Product();
        while (Take("+-−–", out char sign))
        {
            _hasOperation = true;
            decimal start = Plain(left);
            var right = Product();
            decimal change = right.percent ? start * right.value / 100 : right.value;
            left = (sign == '+' ? start + change : start - change, false);
        }
        return left;
    }

    private (decimal value, bool percent) Product()
    {
        var left = Sign();
        while (Take("*/×÷:xX·", out char symbol))
        {
            _hasOperation = true;
            decimal right = Plain(Sign());
            left = (symbol is '/' or '÷' or ':' ? Plain(left) / right : Plain(left) * right, false);
        }
        return left;
    }

    private (decimal value, bool percent) Sign()
    {
        if (Take("+-−–", out char sign))
        {
            var (value, percent) = Sign();
            return (sign == '+' ? value : -value, percent);
        }
        return Power();
    }

    private (decimal value, bool percent) Power()
    {
        var left = Value();
        if (!Take("^", out _)) return left;
        _hasOperation = true;
        return (Raise(Plain(left), Plain(Sign())), false); // 2^3^2 si legge da destra
    }

    private (decimal value, bool percent) Value()
    {
        decimal value;
        if (Take("(", out _))
        {
            value = Plain(Sum());
            if (!Take(")", out _)) throw new FormatException();
        }
        else value = Number();
        if (!Take("%", out _)) return (value, false);
        _hasOperation = true;
        return (value, true);
    }

    private static decimal Plain((decimal value, bool percent) x) => x.percent ? x.value / 100 : x.value;

    private static decimal Raise(decimal number, decimal exponent)
    {
        if (exponent != decimal.Truncate(exponent) || Math.Abs(exponent) > 1000) return (decimal)Math.Pow((double)number, (double)exponent);
        decimal result = 1;
        for (int i = 0; i < Math.Abs(exponent); i++) result *= number;
        return exponent < 0 ? 1 / result : result;
    }

    /// <summary>Un solo separatore è la virgola dei decimali; se ce ne sono di più, separano le migliaia (1.234,5 e 1.000.000).</summary>
    private decimal Number()
    {
        Peek();
        int start = _at;
        while (_at < _text.Length && (char.IsAsciiDigit(_text[_at]) || _text[_at] is '.' or ',')) _at++;
        string digits = _text[start.._at];
        int last = digits.LastIndexOfAny(['.', ',']);
        if (last >= 0 && digits.IndexOfAny(['.', ',']) is var first && first != last)
        {
            bool same = digits[first] == digits[last];
            string whole = same ? digits : digits[..last], rest = same ? "" : digits[(last + 1)..];
            string[] groups = whole.Split(digits[first]);
            if (groups[0].Length is 0 or > 3 || groups.Skip(1).Any(g => g.Length != 3)) throw new FormatException();
            digits = string.Concat(groups) + (same ? "" : "." + rest);
        }
        return decimal.Parse(digits.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
    }
}
