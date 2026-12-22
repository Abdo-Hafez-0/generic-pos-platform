using System.Globalization;
using Catalog.Application.Repositories;
using Catalog.Application.Security;
using Catalog.Contracts.Interfaces;
using Platform.Application.Abstractions.Authorization;
using Platform.Application.Export;
using Platform.Application.Import;
using Platform.Core.Results;

namespace Catalog.Application.Import;

/// <summary>MISS-16: checks a product file against the shop with the columns the person confirmed. Nothing is saved.</summary>
public sealed record CheckProductImportQuery(TableFile File, ProductImportLayout Layout, ExistingProducts Existing);

public sealed class CheckProductImportQueryHandler(
    IProductRepository products,
    ICategoryRepository categories,
    IUnitRepository units,
    IAuthorizationService authorization,
    IProductImportTaxRates? taxRates = null)
{
    public async Task<Result<ProductImportPreview>> HandleAsync(CheckProductImportQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var allowed = await authorization.AuthorizeAsync(CatalogCapabilities.CreateProduct, cancellationToken);
        if (allowed.IsSuccess && query.Existing == ExistingProducts.Update) allowed = await authorization.AuthorizeAsync(CatalogCapabilities.EditProduct, cancellationToken);
        if (allowed.IsFailure) return Result.Failure<ProductImportPreview>(allowed.Error);

        var columns = query.Layout.Columns;
        if (columns.Values.Distinct().Count() != columns.Count)
            return Result.Failure<ProductImportPreview>(Error.Validation("Catalog.Import.ColumnTwice", "The same column of the file is chosen for two things."));
        // a file that only updates may leave out the name; one that names no product at all is matched wrongly
        if (!columns.ContainsKey(ProductImportColumn.Name) && !columns.ContainsKey(ProductImportColumn.Sku) && !columns.ContainsKey(ProductImportColumn.Barcode))
            return Result.Failure<ProductImportPreview>(Error.Validation("Catalog.Import.NameColumnMissing", "Choose which column of the file holds the product names."));

        var shop = new ProductImportShop(
            (await products.GetAllAsync(cancellationToken)).Select(p => new ImportShopProduct(p.Id.Value, p.Sku, p.Barcodes.Select(b => b.Value).ToList(), p.UnitId.Value)).ToList(),
            (await categories.GetAllActiveAsync(cancellationToken)).Select(c => new ImportShopName(c.Id.Value, c.Name)).ToList(),
            (await units.GetAllActiveAsync(cancellationToken)).Select(u => new ImportShopUnit(u.Id.Value, u.Name, u.Abbreviation)).ToList(),
            taxRates is null ? [] : await taxRates.ListAsync(cancellationToken));
        var preview = ProductImportChecker.Check(query.File, query.Layout, query.Existing, shop);
        return preview.Rows.Count == 0
            ? Result.Failure<ProductImportPreview>(Error.Validation("Catalog.Import.NoRows", "There are no products under the headings."))
            : Result.Success(preview);
    }
}

/// <summary>MISS-16 (owner, 2026-12-22): the ready-made workbook to fill in, in the person's language - an empty product sheet and one that explains its columns.</summary>
public static class ProductImportTemplate
{
    public static byte[] Create()
    {
        var columns = Enum.GetValues<ProductImportColumn>();
        var arabic = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft;
        var book = new XlsxWorkbook();
        // Excel would drop a code's leading zeros
        book.AddSheet(ProductImportText.TemplateSheet, columns.Select(Heading).ToList(), arabic, [(int)ProductImportColumn.Sku, (int)ProductImportColumn.Barcode]);
        var help = book.AddSheet(ProductImportText.HelpSheet, [ProductImportText.HelpColumn, ProductImportText.HelpMeaning, ProductImportText.HelpExample], arabic);
        foreach (var column in columns) book.AddRow(help, Heading(column), Text("Help", column), Text("Example", column));
        return book.ToBytes();
    }

    /// <summary>A column's name in the person's language, as the template heads it.</summary>
    public static string Heading(ProductImportColumn column) => Text("Column", column);

    private static string Text(string prefix, ProductImportColumn column) => ProductImportText.ResourceManager.GetString(prefix + column, CultureInfo.CurrentUICulture) ?? column.ToString();
}
