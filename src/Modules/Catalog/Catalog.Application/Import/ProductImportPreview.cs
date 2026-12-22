using System.Globalization;

namespace Catalog.Application.Import;

/// <summary>What happens to a product that is already in the shop (owner, 2026-12-22: chosen at each import).</summary>
public enum ExistingProducts { Skip, Update }

/// <summary>What the import would do with a row.</summary>
public enum ProductImportAction { Add, Update, Skip, Wrong }

/// <summary>Why a row cannot be imported (its sentence: ProductImportText "Problem" + this name).</summary>
public enum ProductImportProblemKind
{
    CellError, NameMissing, NameTooLong, PriceMissing, PriceInvalid, SkuTooLong, BarcodeTooLong, CodeCutShort, CategoryTooLong, UnitUnknown,
    CostInvalid, TaxRateUnknown, TaxRateAmbiguous, ReorderLevelInvalid, OpeningStockInvalid, RepeatsRow, TwoProducts,
}

/// <summary>One mistake: what it is, the column it is in, and what the file says there (for RepeatsRow, the earlier row's number).</summary>
public sealed record ProductImportProblem(ProductImportProblemKind Kind, ProductImportColumn Column, string Value)
{
    /// <summary>The mistake in the person's language, for the preview and the file of wrong rows.</summary>
    public string Describe()
        => string.Format(CultureInfo.CurrentCulture, ProductImportText.ResourceManager.GetString("Problem" + Kind, ProductImportTemplate.Language) ?? Kind.ToString(), Value);
}

/// <summary>
/// What a row says, checked and understood. For a product already in the shop null means "leave it as it is". An empty <see cref="CategoryId"/>
/// with a <see cref="Category"/> is a category the import adds; the same goes for the unit.
/// </summary>
public sealed record ProductImportValues(
    string Sku, string? Name, decimal? Price, string? Barcode, string? Category, Guid? CategoryId, string? Unit, Guid? UnitId,
    decimal? Cost, ImportTax? TaxRate, decimal? ReorderLevel, decimal? OpeningStock);

public sealed record ImportTax(Guid TaxRateId, string Code);

/// <summary>A row of the file: what would happen to it, for which product already in the shop, and its mistakes.</summary>
public sealed record ProductImportRow(
    int Number, ProductImportAction Action, ProductImportValues Values, Guid? ExistingProductId = null, IReadOnlyList<ProductImportProblem>? Mistakes = null)
{
    public IReadOnlyList<ProductImportProblem> Problems => Mistakes ?? [];

    /// <summary>The file gives a stock for a product already in the shop: an import never changes its stock.</summary>
    public bool StockLeftAlone { get; init; }
}

/// <summary>Everything the import would do; nothing is saved yet. The new categories and unit are those the good rows need.</summary>
public sealed record ProductImportPreview(IReadOnlyList<ProductImportRow> Rows, IReadOnlyList<string> NewCategories, string? NewUnit)
{
    /// <summary>The columns the good rows need but this person has no right to fill in; the import refuses while there are any.</summary>
    public IReadOnlyList<ProductImportColumn> NotAllowed { get; init; } = [];

    /// <summary>The rows the import would save.</summary>
    public IEnumerable<ProductImportRow> GoodRows => Rows.Where(r => r.Action is ProductImportAction.Add or ProductImportAction.Update);

    /// <summary>A new product has an opening stock: a warehouse must be chosen for it.</summary>
    public bool HasOpeningStock => GoodRows.Any(r => r.Values.OpeningStock is not null);

    public int Count(ProductImportAction action) => Rows.Count(r => r.Action == action);
}
