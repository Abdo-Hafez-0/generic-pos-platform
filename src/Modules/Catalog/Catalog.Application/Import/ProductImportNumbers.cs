using System.Globalization;
using System.Text;

namespace Catalog.Application.Import;

/// <summary>
/// MISS-16a: a number as people write it in a list - 1250, 1,250.50, 1.250,50, 12,5, ١٢٫٥ - whatever the computer's language. With both marks the
/// last one is the decimal; a lone comma is a thousands mark only where one can stand (1,250), else the decimal (12,5 and 0,250).
/// </summary>
public static class ProductImportNumbers
{
    public static bool TryParse(string? text, out decimal value)
    {
        value = 0m;
        var s = Latin(text ?? string.Empty).Replace(" ", string.Empty, StringComparison.Ordinal).Replace("\u00A0", string.Empty, StringComparison.Ordinal);
        s = s.Replace("٬", string.Empty, StringComparison.Ordinal).Replace('٫', '.');
        if (s.Length == 0) return false;

        var (comma, dot) = (s.LastIndexOf(','), s.LastIndexOf('.'));
        var (thousands, point) = comma >= 0 && dot >= 0 ? (comma > dot ? ('.', ',') : (',', '.'))
            : comma >= 0 ? (Grouped(s, ',') ? (',', '.') : ('.', ','))
            : dot >= 0 && s.IndexOf('.') != dot ? ('.', ',')   // 1.250.000
            : (',', '.');
        if (s.Contains(thousands))
        {
            var whole = s.IndexOf(point) is >= 0 and var p ? s[..p] : s;
            if (!Grouped(whole, thousands) || s[whole.Length..].Contains(thousands)) return false;
            s = s.Replace(thousands.ToString(), string.Empty, StringComparison.Ordinal);
        }

        return decimal.TryParse(s.Replace(point, '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>Arabic-Indic digits as 0-9, everything else unchanged.</summary>
    public static string Latin(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
            sb.Append(c switch
            {
                >= '\u0660' and <= '\u0669' => (char)('0' + (c - '\u0660')),
                >= '\u06F0' and <= '\u06F9' => (char)('0' + (c - '\u06F0')),
                _ => c,
            });
        return sb.ToString();
    }

    /// <summary>1,250 and 12,345,678: one to three digits (not a lone 0), then groups of exactly three.</summary>
    private static bool Grouped(string s, char mark)
    {
        var groups = s.TrimStart('-', '+').Split(mark);
        return groups[0].Length is >= 1 and <= 3 && groups[0][0] != '0' && groups.All(g => g.All(char.IsAsciiDigit)) && groups.Skip(1).All(g => g.Length == 3);
    }
}
