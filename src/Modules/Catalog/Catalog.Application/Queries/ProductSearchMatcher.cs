using System.Globalization;
using System.Text;

namespace Catalog.Application.Queries;

/// <summary>
/// MISS-14a (owner, 2026-12-19: search by name, SKU or barcode, similar spellings too): how well a product matches what was typed at the
/// till - a rank (lower is better) or null for no match.
///
///   0  the SKU or a barcode is exactly what was typed
///   1  the SKU or a barcode starts with it
///   2  the name starts with it
///   3  every word typed starts a word of the name
///   4  every word typed is inside the name or the SKU
///   5  as 4, but a word of 4 letters or more may have one letter wrong, missing, extra or swapped
///
/// Before comparing, case, Arabic diacritics and the tatweel are dropped, the alef forms become a bare alef, ta marbuta becomes ha, alef
/// maqsura becomes ya, the hamza seats become their letter, and Arabic-Indic digits become 0-9 - so "احمد" finds "أحمد" and "عصيره" finds "عصيرة".
/// </summary>
public static class ProductSearchMatcher
{
    /// <summary>The shortest word that may have one letter wrong.</summary>
    public const int FuzzyFrom = 4;

    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var sb = new StringBuilder(text.Length);
        foreach (var raw in text.Normalize(NormalizationForm.FormC))
        {
            var c = char.ToLowerInvariant(raw);
            if (c is >= '\u064B' and <= '\u065F' or '\u0670' or '\u0640') continue;   // diacritics, the superscript alef, tatweel
            sb.Append(c switch
            {
                'أ' or 'إ' or 'آ' or 'ٱ' => 'ا',
                'ة' => 'ه',
                'ى' => 'ي',
                'ؤ' => 'و',
                'ئ' => 'ي',
                >= '\u0660' and <= '\u0669' => (char)('0' + (c - '\u0660')),   // Arabic-Indic digits
                >= '\u06F0' and <= '\u06F9' => (char)('0' + (c - '\u06F0')),   // Eastern Arabic-Indic digits
                _ => c,
            });
        }

        return sb.ToString().Trim();
    }

    private static readonly char[] Separators = [' ', '\t', '-', '_', '/', '\\', '.', ',', '(', ')', '[', ']', '+', '&', '|', ':', ';', '"', '\''];

    public static string[] Words(string normalized) => normalized.Split(Separators, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The rank of the product for <paramref name="query"/> (null: it does not match).</summary>
    public static int? Rank(string query, string sku, string name, IEnumerable<string> barcodes)
    {
        var q = Normalize(query);
        if (q.Length == 0) return null;
        var codes = barcodes.Select(Normalize).Append(Normalize(sku)).Where(c => c.Length > 0).ToList();
        if (codes.Any(c => c == q)) return 0;
        if (codes.Any(c => c.StartsWith(q, StringComparison.Ordinal))) return 1;

        var n = Normalize(name);
        if (n.StartsWith(q, StringComparison.Ordinal)) return 2;

        var typed = Words(q);
        if (typed.Length == 0) return null;
        var nameWords = Words(n);
        if (typed.All(t => nameWords.Any(w => w.StartsWith(t, StringComparison.Ordinal)))) return 3;

        var sk = Normalize(sku);
        if (typed.All(t => n.Contains(t, StringComparison.Ordinal) || sk.Contains(t, StringComparison.Ordinal))) return 4;

        bool Near(string t) => n.Contains(t, StringComparison.Ordinal) || sk.Contains(t, StringComparison.Ordinal)
                               || (t.Length >= FuzzyFrom && nameWords.Any(w => OneEditAway(t, w) || (w.Length > t.Length && OneEditAway(t, w[..t.Length]))));
        return typed.All(Near) ? 5 : null;
    }

    /// <summary>The two words differ by at most one letter changed, added, removed, or two neighbours swapped.</summary>
    public static bool OneEditAway(string a, string b)
    {
        if (a == b) return true;
        if (Math.Abs(a.Length - b.Length) > 1) return false;
        if (a.Length == b.Length)
        {
            var diff = new List<int>(3);
            for (var i = 0; i < a.Length && diff.Count <= 2; i++) if (a[i] != b[i]) diff.Add(i);
            return diff.Count == 1 || (diff.Count == 2 && diff[1] == diff[0] + 1 && a[diff[0]] == b[diff[1]] && a[diff[1]] == b[diff[0]]);
        }

        var (shorter, longer) = a.Length < b.Length ? (a, b) : (b, a);
        for (var i = 0; i < shorter.Length; i++)
            if (shorter[i] != longer[i]) return shorter[i..] == longer[(i + 1)..];
        return true;   // the extra letter is the last one
    }

    /// <summary>For tests and logs: the culture-independent form used to sort equal ranks.</summary>
    public static int CompareNames(string x, string y) => string.Compare(x, y, CultureInfo.CurrentCulture, CompareOptions.IgnoreCase);
}
