using System.Text;

namespace NovaShell.Services;

/// <summary>
/// Un codice QR per un indirizzo breve, fino a 106 caratteri ASCII: versioni da 2 a 5, correzione minima.
/// Sullo schermo il codice è sempre integro, quindi conviene averlo con i quadretti più grandi.
/// </summary>
public static class QrCode
{
    // Versione, byte di dati, byte di correzione: fino alla 5 c'è un blocco solo
    private static readonly (int Version, int Data, int Check)[] Sizes = [(2, 34, 10), (3, 55, 15), (4, 80, 20), (5, 108, 26)];

    /// <returns>I quadretti scuri, come [x, y], senza il bordo chiaro attorno.</returns>
    public static bool[,] Make(string text)
    {
        byte[] content = Encoding.ASCII.GetBytes(text);
        var (version, dataLength, checkLength) = Sizes.FirstOrDefault(s => content.Length + 2 <= s.Data);
        if (version == 0) throw new ArgumentException("Testo troppo lungo per il codice QR", nameof(text));

        // Mezzo byte per il tipo (4 = byte), uno per la lunghezza, il testo e mezzo byte vuoto
        var data = new byte[dataLength];
        data[0] = (byte)(0x40 | content.Length >> 4);
        data[1] = (byte)(content.Length << 4);
        for (int i = 0; i < content.Length; i++)
        {
            data[i + 1] |= (byte)(content[i] >> 4);
            data[i + 2] = (byte)(content[i] << 4);
        }
        for (int i = content.Length + 2, n = 0; i < dataLength; i++, n++) data[i] = (byte)(n % 2 == 0 ? 0xEC : 0x11);
        byte[] all = [.. data, .. Check(data, checkLength)];

        bool[,]? best = null;
        int bestPenalty = int.MaxValue;
        for (int mask = 0; mask < 8; mask++)
        {
            var modules = Draw(17 + 4 * version, all, mask);
            int penalty = Penalty(modules);
            if (penalty < bestPenalty) (best, bestPenalty) = (modules, penalty);
        }
        return best!;
    }

    private static bool[,] Draw(int size, byte[] data, int mask)
    {
        var dark = new bool[size, size];
        var used = new bool[size, size];
        void Set(int x, int y, bool value)
        {
            if (x < 0 || y < 0 || x >= size || y >= size) return;
            (dark[x, y], used[x, y]) = (value, true);
        }

        for (int i = 0; i < size; i++)
        {
            Set(6, i, i % 2 == 0);
            Set(i, 6, i % 2 == 0);
        }
        // I tre angoli, con il bordo chiaro, e il riquadro piccolo nel quarto
        foreach (var (cx, cy) in new[] { (3, 3), (size - 4, 3), (3, size - 4) })
            for (int dx = -4; dx <= 4; dx++)
                for (int dy = -4; dy <= 4; dy++) Set(cx + dx, cy + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) is not (2 or 4));
        for (int dx = -2; dx <= 2; dx++)
            for (int dy = -2; dy <= 2; dy++) Set(size - 7 + dx, size - 7 + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);

        // Correzione "L" (01) e maschera, con i loro 10 bit di controllo, scritti due volte
        int format = 1 << 3 | mask, rest = format;
        for (int i = 0; i < 10; i++) rest = rest << 1 ^ (rest >> 9) * 0x537;
        int bits = (format << 10 | rest) ^ 0x5412;
        bool Bit(int i) => (bits >> i & 1) != 0;
        for (int i = 0; i <= 5; i++) Set(8, i, Bit(i));
        Set(8, 7, Bit(6));
        Set(8, 8, Bit(7));
        Set(7, 8, Bit(8));
        for (int i = 9; i < 15; i++) Set(14 - i, 8, Bit(i));
        for (int i = 0; i < 8; i++) Set(size - 1 - i, 8, Bit(i));
        for (int i = 8; i < 15; i++) Set(8, size - 15 + i, Bit(i));
        Set(8, size - 8, true);

        // I dati vanno su e giù a coppie di colonne, da destra, saltando ciò che c'è già
        int next = 0;
        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (int step = 0; step < size; step++)
            {
                int y = (right + 1 & 2) == 0 ? size - 1 - step : step;
                for (int x = right; x >= right - 1; x--)
                {
                    if (used[x, y]) continue;
                    bool value = next < data.Length * 8 && (data[next / 8] >> 7 - next % 8 & 1) != 0;
                    next++;
                    dark[x, y] = value ^ mask switch
                    {
                        0 => (x + y) % 2 == 0,
                        1 => y % 2 == 0,
                        2 => x % 3 == 0,
                        3 => (x + y) % 3 == 0,
                        4 => (x / 3 + y / 2) % 2 == 0,
                        5 => x * y % 2 + x * y % 3 == 0,
                        6 => (x * y % 2 + x * y % 3) % 2 == 0,
                        _ => ((x + y) % 2 + x * y % 3) % 2 == 0,
                    };
                }
            }
        }
        return dark;
    }

    /// <summary>I byte di correzione: resto della divisione per il polinomio di Reed-Solomon.</summary>
    private static byte[] Check(byte[] data, int length)
    {
        var divisor = new byte[length];
        divisor[^1] = 1;
        byte root = 1;
        for (int i = 0; i < length; i++)
        {
            for (int j = 0; j < length; j++)
            {
                divisor[j] = Multiply(divisor[j], root);
                if (j + 1 < length) divisor[j] ^= divisor[j + 1];
            }
            root = Multiply(root, 2);
        }
        var result = new byte[length];
        foreach (byte b in data)
        {
            byte factor = (byte)(b ^ result[0]);
            Array.Copy(result, 1, result, 0, length - 1);
            result[^1] = 0;
            for (int i = 0; i < length; i++) result[i] ^= Multiply(divisor[i], factor);
        }
        return result;
    }

    private static byte Multiply(byte a, byte b)
    {
        int result = 0;
        for (int i = 7; i >= 0; i--) result = result << 1 ^ (result >> 7) * 0x11D ^ (b >> i & 1) * a;
        return (byte)result;
    }

    /// <summary>Quanto è difficile da leggere: file lunghe, blocchi pieni, troppo scuro o troppo chiaro.</summary>
    private static int Penalty(bool[,] m)
    {
        int size = m.GetLength(0), penalty = 0, count = 0;
        for (int a = 0; a < size; a++)
        {
            int row = 0, column = 0;
            for (int b = 0; b < size; b++)
            {
                if (m[a, b]) count++;
                row = b > 0 && m[b, a] == m[b - 1, a] ? row + 1 : 1;
                column = b > 0 && m[a, b] == m[a, b - 1] ? column + 1 : 1;
                penalty += (row == 5 ? 3 : row > 5 ? 1 : 0) + (column == 5 ? 3 : column > 5 ? 1 : 0);
                if (a > 0 && b > 0 && m[a, b] == m[a - 1, b] && m[a, b] == m[a, b - 1] && m[a, b] == m[a - 1, b - 1]) penalty += 3;
            }
        }
        return penalty + Math.Abs(count * 20 - size * size * 10) / (size * size) * 10;
    }
}
