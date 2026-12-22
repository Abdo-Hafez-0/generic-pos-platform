using System.Globalization;
using System.Text.RegularExpressions;
using Catalog.Application.Queries;
using Catalog.Contracts.Models;
using Platform.Application.Import;

namespace Catalog.Application.Import;

/// <summary>What the shop already has, for checking a file against it.</summary>
public sealed record ProductImportShop(
    IReadOnlyList<ImportShopProduct> Products, IReadOnlyList<ImportShopName> Categories, IReadOnlyList<ImportShopUnit> Units, IReadOnlyList<ImportTaxRate> TaxRates);

public sealed record ImportShopProduct(Guid Id, string Sku, IReadOnlyList<string> Barcodes, Guid UnitId);

public sealed record ImportShopName(Guid Id, string Name);

public sealed record ImportShopUnit(Guid Id, string Name, string Abbreviation);

/// <summary>
/// MISS-16a: checks every row of a product file against the shop - what it would add, update or skip, and what is wrong and why. Reads and
/// decides only; saving is the import's (16b).
/// </summary>
public sealed partial class ProductImportChecker
{
    private const decimal MaxMoney = 1_000_000_000m;
    private const decimal MaxQuantity = 1_000_000m;
    private static readonly HashSet<string> CellErrors = new(StringComparer.OrdinalIgnoreCase) { "#N/A", "#REF!", "#VALUE!", "#NAME?", "#DIV/0!", "#NULL!", "#NUM!", "#SPILL!", "#CALC!" };

    private readonly IReadOnlyDictionary<ProductImportColumn, int> _columns;
    private readonly ExistingProducts _existing;
    private readonly ProductImportShop _shop;
    private readonly Dictionary<string, ImportShopProduct> _bySku = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ImportShopProduct> _byBarcode = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ImportShopName> _categories = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _newCategories = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _skuRows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _barcodeRows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, int> _productRows = [];
    private readonly HashSet<string> _takenSkus;
    private readonly ImportShopUnit? _usualUnit;
    private int _generated;

    private ProductImportChecker(TableFile file, ProductImportLayout layout, ExistingProducts existing, ProductImportShop shop)
    {
        (_columns, _existing, _shop) = (layout.Columns, existing, shop);
        foreach (var product in shop.Products)
        {
            _bySku.TryAdd(product.Sku, product);
            foreach (var barcode in product.Barcodes) _byBarcode.TryAdd(barcode, product);
        }

        foreach (var category in shop.Categories) _categories.TryAdd(Key(category.Name), category);
        _takenSkus = new HashSet<string>(_bySku.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var row in file.Rows.Skip(layout.HeaderIndex + 1))   // a generated SKU never takes one the file uses further down
        {
            _takenSkus.Add(Text(row, ProductImportColumn.Sku));
            _takenSkus.Add(Barcode(row));
        }

        // the shop's usual unit: the one most of its products use, else a piece, else the first
        var used = shop.Products.GroupBy(p => p.UnitId).ToDictionary(g => g.Key, g => g.Count());
        _usualUnit = shop.Units.OrderByDescending(u => used.GetValueOrDefault(u.Id)).ThenByDescending(u => PieceNames.Contains(Key(u.Name)) || PieceNames.Contains(Key(u.Abbreviation))).FirstOrDefault();
    }

    private static readonly HashSet<string> PieceNames = new[] { "piece", "pc", "pcs", "قطعة", "حبة" }.Select(Key).ToHashSet(StringComparer.Ordinal);
    private static readonly string[] GeneralNames = [Key("General"), Key("عام")];

    public static ProductImportPreview Check(TableFile file, ProductImportLayout layout, ExistingProducts existing, ProductImportShop shop)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(shop);
        var checker = new ProductImportChecker(file, layout, existing, shop);
        var rows = file.Rows.Skip(layout.HeaderIndex + 1).Where(checker.SaysSomething).Select(checker.CheckRow).ToList();
        var good = rows.Where(r => r.Action is ProductImportAction.Add or ProductImportAction.Update).Select(r => r.Values).ToList();
        return new ProductImportPreview(rows,
            good.Where(v => v.Category is not null && v.CategoryId is null).Select(v => v.Category!).Distinct(StringComparer.Ordinal).ToList(),
            good.FirstOrDefault(v => v.Unit is not null && v.UnitId is null)?.Unit);
    }

    /// <summary>A row with nothing in the matched columns (a total, a note at the side) is not a product.</summary>
    private bool SaysSomething(TableRow row) => _columns.Values.Any(c => row.Cell(c).Length > 0);

    private ProductImportRow CheckRow(TableRow row)
    {
        var problems = new List<ProductImportProblem>();
        void Wrong(ProductImportProblemKind kind, ProductImportColumn column, string value) => problems.Add(new ProductImportProblem(kind, column, value));

        var sku = Text(row, ProductImportColumn.Sku).ToUpperInvariant();
        var barcode = Barcode(row);
        var bySku = sku.Length > 0 ? _bySku.GetValueOrDefault(sku) : null;
        var byBarcode = barcode.Length > 0 ? _byBarcode.GetValueOrDefault(barcode) ?? (sku.Length == 0 ? _bySku.GetValueOrDefault(barcode) : null) : null;
        var product = bySku ?? byBarcode;
        var twoProducts = bySku is not null && byBarcode is not null && bySku.Id != byBarcode.Id;
        if (twoProducts) Wrong(ProductImportProblemKind.TwoProducts, ProductImportColumn.Barcode, barcode);
        else if (product is not null && _existing == ExistingProducts.Skip)
            return new ProductImportRow(row.Number, ProductImportAction.Skip, Said(row, product.Sku, barcode), product.Id);

        foreach (var (column, index) in _columns)
            if (CellErrors.Contains(row.Cell(index))) Wrong(ProductImportProblemKind.CellError, column, row.Cell(index));

        // the codes: a long barcode opened in Excel and saved as CSV is cut short to 6.291E+12 for good
        if (CutShort().IsMatch(sku)) Wrong(ProductImportProblemKind.CodeCutShort, ProductImportColumn.Sku, sku);
        else if (sku.Length > 50) Wrong(ProductImportProblemKind.SkuTooLong, ProductImportColumn.Sku, sku);
        if (CutShort().IsMatch(barcode)) Wrong(ProductImportProblemKind.CodeCutShort, ProductImportColumn.Barcode, barcode);
        else if (barcode.Length > 100) Wrong(ProductImportProblemKind.BarcodeTooLong, ProductImportColumn.Barcode, barcode);
        if (!twoProducts && RepeatedRow(sku, barcode, product, row.Number) is { } repeat)
            Wrong(ProductImportProblemKind.RepeatsRow, repeat.Column, repeat.Row.ToString(CultureInfo.CurrentCulture));

        var name = Text(row, ProductImportColumn.Name);
        if (name.Length == 0 && product is null) Wrong(ProductImportProblemKind.NameMissing, ProductImportColumn.Name, name);
        if (name.Length > 200) Wrong(ProductImportProblemKind.NameTooLong, ProductImportColumn.Name, name);

        var price = Number(ProductImportColumn.Price, ProductImportProblemKind.PriceInvalid, MaxMoney, decimals: 3);
        if (Text(row, ProductImportColumn.Price).Length == 0 && product is null) Wrong(ProductImportProblemKind.PriceMissing, ProductImportColumn.Price, string.Empty);
        var cost = Number(ProductImportColumn.Cost, ProductImportProblemKind.CostInvalid, MaxMoney, decimals: null);
        if (cost is { } c) cost = Math.Round(c, Catalog.Domain.Entities.Product.CostDecimals, MidpointRounding.AwayFromZero);   // a worked-out cost, as an average cost is kept
        var reorder = Number(ProductImportColumn.ReorderLevel, ProductImportProblemKind.ReorderLevelInvalid, MaxQuantity, decimals: 3);
        var stock = Number(ProductImportColumn.OpeningStock, ProductImportProblemKind.OpeningStockInvalid, MaxQuantity, decimals: 3);

        var category = Text(row, ProductImportColumn.Category);
        if (category.Length > 100) Wrong(ProductImportProblemKind.CategoryTooLong, ProductImportColumn.Category, category);
        var unitText = Text(row, ProductImportColumn.Unit);
        var unit = unitText.Length == 0 ? null : _shop.Units.FirstOrDefault(u => Key(u.Name) == Key(unitText)) ?? _shop.Units.FirstOrDefault(u => Key(u.Abbreviation) == Key(unitText));
        if (unitText.Length > 0 && unit is null) Wrong(ProductImportProblemKind.UnitUnknown, ProductImportColumn.Unit, unitText);
        var tax = TaxRate(Text(row, ProductImportColumn.TaxRate), Wrong);

        if (problems.Count > 0)
        {
            // one cell, one mistake: a formula error is not also "not a number"
            var cellErrors = problems.Where(p => p.Kind == ProductImportProblemKind.CellError).Select(p => p.Column).ToHashSet();
            var kept = problems.Where(p => p.Kind == ProductImportProblemKind.CellError || !cellErrors.Contains(p.Column)).ToList();
            return new ProductImportRow(row.Number, ProductImportAction.Wrong, Said(row, sku, barcode), product?.Id, kept);
        }

        var (categoryName, categoryId) = category.Length > 0 ? Category(category) : product is null ? GeneralCategory() : (null, null);
        if (unit is null && product is null) unit = _usualUnit;
        var unitName = unit?.Name ?? (product is null ? ProductImportText.PieceName : null);   // a shop without any unit gets "Piece"
        var values = new ProductImportValues(
            product?.Sku ?? NewSku(sku, barcode), NullIfEmpty(name), price, NullIfEmpty(barcode), categoryName, categoryId, unitName, unit?.Id,
            cost, tax, reorder, product is null && stock > 0m ? stock : null);
        return new ProductImportRow(row.Number, product is null ? ProductImportAction.Add : ProductImportAction.Update, values, product?.Id) { StockLeftAlone = product is not null && stock is not null };

        decimal? Number(ProductImportColumn column, ProductImportProblemKind kind, decimal max, int? decimals)
        {
            var text = Text(row, column);
            if (text.Length == 0) return null;
            if (ProductImportNumbers.TryParse(text, out var value) && value >= 0m && value <= max && (decimals is not { } d || decimal.Round(value, d) == value)) return value;
            Wrong(kind, column, text);
            return null;
        }
    }

    /// <summary>What the file says, as far as it can be shown without deciding anything (a skipped or a wrong row).</summary>
    private ProductImportValues Said(TableRow row, string sku, string barcode)
    {
        decimal? Shown(ProductImportColumn column) => ProductImportNumbers.TryParse(Text(row, column), out var value) ? value : null;
        return new ProductImportValues(sku, NullIfEmpty(Text(row, ProductImportColumn.Name)), Shown(ProductImportColumn.Price), NullIfEmpty(barcode),
            NullIfEmpty(Text(row, ProductImportColumn.Category)), null, NullIfEmpty(Text(row, ProductImportColumn.Unit)), null,
            Shown(ProductImportColumn.Cost), null, Shown(ProductImportColumn.ReorderLevel), Shown(ProductImportColumn.OpeningStock));
    }

    /// <summary>An earlier row with the same SKU or barcode, or for the same product of the shop; this row is remembered for the ones after it.</summary>
    private (ProductImportColumn Column, int Row)? RepeatedRow(string sku, string barcode, ImportShopProduct? product, int number)
    {
        (ProductImportColumn, int)? found = null;
        if (sku.Length > 0 && !_skuRows.TryAdd(sku, number)) found = (ProductImportColumn.Sku, _skuRows[sku]);
        if (barcode.Length > 0 && !_barcodeRows.TryAdd(barcode, number)) found ??= (ProductImportColumn.Barcode, _barcodeRows[barcode]);
        // without a SKU the barcode becomes it, so it may not be another row's SKU
        if (sku.Length == 0 && barcode.Length > 0 && !_skuRows.TryAdd(barcode, number)) found ??= (ProductImportColumn.Barcode, _skuRows[barcode]);
        if (product is not null && !_productRows.TryAdd(product.Id, number))
            found ??= (sku.Length > 0 ? ProductImportColumn.Sku : ProductImportColumn.Barcode, _productRows[product.Id]);
        return found;
    }

    private ImportTax? TaxRate(string text, Action<ProductImportProblemKind, ProductImportColumn, string> wrong)
    {
        if (text.Length == 0) return null;   // the shop's usual rate applies
        var named = _shop.TaxRates.Where(r => Key(r.Code) == Key(text)).ToList();
        if (named.Count == 0) named = _shop.TaxRates.Where(r => Key(r.Name) == Key(text)).ToList();
        if (named.Count == 0)
        {
            // 14%, 14, or 0.14 as Excel stores a cell shown as 14%
            var percent = text.Contains('%') || text.Contains('٪');
            if (ProductImportNumbers.TryParse(text.Replace("%", string.Empty, StringComparison.Ordinal).Replace("٪", string.Empty, StringComparison.Ordinal), out var number))
            {
                named = _shop.TaxRates.Where(r => r.Rate == number / 100m).ToList();
                if (named.Count == 0 && !percent && number < 1m) named = _shop.TaxRates.Where(r => r.Rate == number).ToList();
            }
        }

        if (named.Count == 1) return new ImportTax(named[0].TaxRateId, named[0].Code);
        wrong(named.Count == 0 ? ProductImportProblemKind.TaxRateUnknown : ProductImportProblemKind.TaxRateAmbiguous, ProductImportColumn.TaxRate, text);
        return null;
    }

    /// <summary>The shop's category of that name however it is spelled, else one to add (the first spelling in the file is kept).</summary>
    private (string? Name, Guid? Id) Category(string name)
    {
        var key = Key(name);
        if (_categories.TryGetValue(key, out var known)) return (known.Name, known.Id);
        if (!_newCategories.TryGetValue(key, out var added)) _newCategories[key] = added = name;
        return (added, null);
    }

    private (string? Name, Guid? Id) GeneralCategory()
    {
        foreach (var key in GeneralNames)
            if (_categories.TryGetValue(key, out var known)) return (known.Name, known.Id);
        foreach (var key in GeneralNames)
            if (_newCategories.TryGetValue(key, out var added)) return (added, null);
        return Category(ProductImportText.GeneralCategoryName);
    }

    /// <summary>The file's SKU, else the barcode, else the next free P-00001.</summary>
    private string NewSku(string sku, string barcode)
    {
        if (sku.Length > 0) return sku;
        if (barcode.Length is > 0 and <= 50) return barcode.ToUpperInvariant();
        string next;
        do next = "P-" + (++_generated).ToString("00000", CultureInfo.InvariantCulture);
        while (!_takenSkus.Add(next));
        return next;
    }

    private string Text(TableRow row, ProductImportColumn column) => _columns.TryGetValue(column, out var index) ? row.Cell(index) : string.Empty;

    private string Barcode(TableRow row) => ProductImportNumbers.Latin(Text(row, ProductImportColumn.Barcode));

    /// <summary>A name for comparing: case, spacing and Arabic spelling variants make no difference.</summary>
    private static string Key(string name) => string.Join(' ', ProductSearchMatcher.Normalize(name).Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static string? NullIfEmpty(string text) => text.Length == 0 ? null : text;

    [GeneratedRegex(@"^\d([.,]\d+)?[eE]\+\d+$")]
    private static partial Regex CutShort();
}
