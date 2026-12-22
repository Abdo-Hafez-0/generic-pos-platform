using Catalog.Application.Queries;
using Platform.Application.Import;

namespace Catalog.Application.Import;

/// <summary>MISS-16: what a column of a product file can fill in, in the template's order.</summary>
public enum ProductImportColumn { Name, Price, Sku, Barcode, Category, Unit, Cost, TaxRate, ReorderLevel, OpeningStock }

/// <summary>Which row of the file holds the headings (an index into its rows) and which column is what; the person corrects it on screen.</summary>
public sealed record ProductImportLayout(int HeaderIndex, IReadOnlyDictionary<ProductImportColumn, int> Columns);

/// <summary>
/// MISS-16 (owner, 2026-12-22): guesses a file's columns from their headings, in English or Arabic. Only headings that are known are matched -
/// a wrong guess ("Supplier name" taken for the product's name) costs more than one left to the person.
/// </summary>
public static class ProductImportColumns
{
    /// <summary>A title or a shop's name may stand above the headings.</summary>
    private const int HeaderSearchRows = 10;

    /// <summary>Each heading's column and how plainly it says so (its place in the list): "Name" is taken before "Description".</summary>
    private static readonly Dictionary<string, (ProductImportColumn Column, int Rank)> Known = Build(new()
    {
        [ProductImportColumn.Name] = ["name", "product", "product name", "item", "item name", "title", "description", "product description", "item description",
            "اسم", "الاسم", "المنتج", "اسم المنتج", "الصنف", "اسم الصنف", "البيان", "الوصف", "السلعة", "اسم السلعة"],
        [ProductImportColumn.Price] = ["price", "selling price", "sale price", "sales price", "sell price", "retail price", "unit price", "retail",
            "السعر", "سعر", "سعر البيع", "سعر الوحدة", "سعر المستهلك", "سعر القطاعي", "سعر التجزئة"],
        [ProductImportColumn.Sku] = ["sku", "code", "product code", "item code", "item no", "item number", "product no", "product number", "product id", "item id", "reference", "ref",
            "الكود", "كود", "كود الصنف", "كود المنتج", "رمز", "الرمز", "رمز الصنف", "رمز المنتج", "رقم الصنف", "رقم المنتج"],
        [ProductImportColumn.Barcode] = ["barcode", "bar code", "product barcode", "item barcode", "ean", "ean13", "upc", "gtin",
            "باركود", "الباركود", "بار كود", "رمز الباركود", "كود الباركود", "الرمز الشريطي", "باركود الصنف", "باركود المنتج"],
        [ProductImportColumn.Category] = ["category", "product category", "item category", "group", "product group", "item group", "department", "section",
            "الفئة", "فئة", "فئة المنتج", "المجموعة", "مجموعة", "مجموعة الصنف", "القسم", "قسم", "التصنيف", "تصنيف"],
        [ProductImportColumn.Unit] = ["unit", "uom", "unit of measure", "measure", "unit name",
            "الوحدة", "وحدة", "وحدة القياس", "وحدة البيع"],
        [ProductImportColumn.Cost] = ["cost", "cost price", "unit cost", "purchase price", "buying price", "buy price", "purchase cost",
            "التكلفة", "تكلفة", "سعر التكلفة", "سعر الشراء", "تكلفة الوحدة"],
        [ProductImportColumn.TaxRate] = ["tax", "tax rate", "vat", "vat rate", "tax code", "tax percent", "vat percent",
            "الضريبة", "ضريبة", "نسبة الضريبة", "معدل الضريبة", "ضريبة القيمة المضافة", "رمز الضريبة"],
        [ProductImportColumn.ReorderLevel] = ["reorder level", "reorder point", "reorder", "minimum stock", "min stock", "minimum quantity", "min qty", "low stock",
            "حد إعادة الطلب", "حد الطلب", "الحد الأدنى", "حد أدنى", "الحد الأدنى للمخزون"],
        [ProductImportColumn.OpeningStock] = ["opening stock", "opening quantity", "opening qty", "stock", "quantity", "qty", "on hand", "quantity on hand", "in stock", "stock quantity", "balance",
            "المخزون", "الكمية", "كمية", "رصيد", "الرصيد", "رصيد أول المدة", "رصيد افتتاحي", "الرصيد الافتتاحي", "المخزون الافتتاحي", "الكمية المتاحة"],
    });

    /// <summary>Currency words that may stand beside a heading: "Price (EGP)", "السعر بالجنيه".</summary>
    private static readonly HashSet<string> Ignored = new[] { "egp", "sar", "le", "sr", "usd", "جنيه", "بالجنيه", "ريال", "بالريال", "ج", "م", "ر", "س" }
        .Select(ProductSearchMatcher.Normalize).ToHashSet(StringComparer.Ordinal);

    /// <summary>The heading row (the one with the most known headings among the first rows) and its columns; the plainest heading wins, then the first.</summary>
    public static ProductImportLayout Guess(TableFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var best = new ProductImportLayout(-1, new Dictionary<ProductImportColumn, int>());
        for (var i = 0; i < Math.Min(HeaderSearchRows, file.Rows.Count); i++)
            if (Match(file.Rows[i]) is var columns && columns.Count > best.Columns.Count)
                best = new ProductImportLayout(i, columns);
        if (best.HeaderIndex >= 0) return best;

        // no heading is known: the first row that looks like headings, for the person to match
        var index = file.Rows.Take(HeaderSearchRows).ToList().FindIndex(r => r.Cells.Count(c => !string.IsNullOrWhiteSpace(c)) >= 2);
        return best with { HeaderIndex = Math.Max(0, index) };
    }

    /// <summary>The columns of one row taken as headings.</summary>
    public static IReadOnlyDictionary<ProductImportColumn, int> Match(TableRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Cells
            .Select((_, i) => (Index: i, Known: Of(row.Cell(i))))
            .Where(x => x.Known is not null)
            .GroupBy(x => x.Known!.Value.Column)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.Known!.Value.Rank).ThenBy(x => x.Index).First().Index);
    }

    private static (ProductImportColumn Column, int Rank)? Of(string heading)
        => Known.TryGetValue(Key(heading, dropCurrency: false), out var known) || Known.TryGetValue(Key(heading, dropCurrency: true), out known) ? known : null;

    /// <summary>The heading's words run together: case, spaces, marks and Arabic spelling variants make no difference.</summary>
    private static string Key(string heading, bool dropCurrency)
    {
        var normalized = new string(ProductSearchMatcher.Normalize(heading).Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray());
        return string.Concat(normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !dropCurrency || !Ignored.Contains(w)));
    }

    private static Dictionary<string, (ProductImportColumn Column, int Rank)> Build(Dictionary<ProductImportColumn, string[]> headings)
        => headings.SelectMany(h => h.Value.Select((text, rank) => (Key: Key(text, dropCurrency: false), Column: h.Key, Rank: rank)).DistinctBy(x => x.Key))   // "bar code" is "barcode"; one heading for two columns is an error
            .ToDictionary(x => x.Key, x => (x.Column, x.Rank), StringComparer.Ordinal);
}
