using Catalog.Application.Repositories;
using Catalog.Application.Security;
using Catalog.Contracts.Interfaces;
using Catalog.Domain.Entities;
using Platform.Application.Abstractions.Authorization;
using Platform.Application.Import;
using Platform.Core.Results;

namespace Catalog.Application.Import;

/// <summary>
/// MISS-16: a product file checked against the shop as it is now. The preview and the import both go through here, so the import decides from
/// the shop's state at the moment it saves, never from an old preview.
/// </summary>
public sealed class ProductImportReview(
    IProductRepository products,
    ICategoryRepository categories,
    IUnitRepository units,
    IAuthorizationService authorization,
    IProductImportTaxRates? taxRates = null,
    IProductImportStock? stock = null)
{
    public async Task<Result<(ProductImportPreview Preview, IReadOnlyDictionary<Guid, Product> Products)>> RunAsync(
        TableFile file, ProductImportLayout layout, ExistingProducts existing, CancellationToken cancellationToken)
    {
        static Result<(ProductImportPreview, IReadOnlyDictionary<Guid, Product>)> Refuse(Error error) => Result.Failure<(ProductImportPreview, IReadOnlyDictionary<Guid, Product>)>(error);

        var allowed = await authorization.AuthorizeAsync(CatalogCapabilities.CreateProduct, cancellationToken);
        if (allowed.IsSuccess && existing == ExistingProducts.Update) allowed = await authorization.AuthorizeAsync(CatalogCapabilities.EditProduct, cancellationToken);
        if (allowed.IsFailure) return Refuse(allowed.Error);

        var columns = layout.Columns;
        if (columns.Values.Distinct().Count() != columns.Count)
            return Refuse(Error.Validation("Catalog.Import.ColumnTwice", "The same column of the file is chosen for two things."));
        // a file that only updates may leave out the name; one that names no product at all is matched wrongly
        if (!columns.ContainsKey(ProductImportColumn.Name) && !columns.ContainsKey(ProductImportColumn.Sku) && !columns.ContainsKey(ProductImportColumn.Barcode))
            return Refuse(Error.Validation("Catalog.Import.NameColumnMissing", "Choose which column of the file holds the product names."));

        var shopProducts = await products.GetAllAsync(cancellationToken);
        var shop = new ProductImportShop(
            shopProducts.Select(p => new ImportShopProduct(p.Id.Value, p.Sku, p.Barcodes.Select(b => b.Value).ToList(), p.UnitId.Value)).ToList(),
            (await categories.GetAllActiveAsync(cancellationToken)).Select(c => new ImportShopName(c.Id.Value, c.Name)).ToList(),
            (await units.GetAllActiveAsync(cancellationToken)).Select(u => new ImportShopUnit(u.Id.Value, u.Name, u.Abbreviation)).ToList(),
            taxRates is null ? [] : await taxRates.ListAsync(cancellationToken));
        var preview = ProductImportChecker.Check(file, layout, existing, shop);
        if (preview.Rows.Count == 0) return Refuse(Error.Validation("Catalog.Import.NoRows", "There are no products under the headings."));

        preview = preview with { NotAllowed = await NotAllowedAsync(preview, cancellationToken) };
        return Result.Success<(ProductImportPreview, IReadOnlyDictionary<Guid, Product>)>((preview, shopProducts.ToDictionary(p => p.Id.Value)));
    }

    /// <summary>The columns whose good rows need a right this person does not have: each asks for the same right as the screen it replaces.</summary>
    private async Task<IReadOnlyList<ProductImportColumn>> NotAllowedAsync(ProductImportPreview preview, CancellationToken cancellationToken)
    {
        var good = preview.GoodRows.ToList();
        var refused = new List<ProductImportColumn>();
        if (preview.NewCategories.Count > 0 && !await authorization.IsAllowedAsync(CatalogCapabilities.ManageCategories, cancellationToken)) refused.Add(ProductImportColumn.Category);
        if (preview.NewUnit is not null && !await authorization.IsAllowedAsync(CatalogCapabilities.ManageUnits, cancellationToken)) refused.Add(ProductImportColumn.Unit);
        // as on the Products screen: whoever may not see a product's cost may not change it either (a new product may be given one)
        if (good.Any(r => r.Action == ProductImportAction.Update && r.Values.Cost is not null) && !await authorization.IsAllowedAsync(CatalogCapabilities.ViewCost, cancellationToken))
            refused.Add(ProductImportColumn.Cost);
        if (good.Any(r => r.Values.TaxRate is not null) && (taxRates is null || !await taxRates.CanAssignAsync(cancellationToken))) refused.Add(ProductImportColumn.TaxRate);
        if (preview.HasOpeningStock && (stock is null || !await stock.CanReceiveAsync(cancellationToken))) refused.Add(ProductImportColumn.OpeningStock);
        return refused;
    }
}
