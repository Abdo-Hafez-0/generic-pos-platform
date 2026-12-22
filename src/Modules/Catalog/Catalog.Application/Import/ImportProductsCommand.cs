using System.Globalization;
using Catalog.Application.Abstractions;
using Catalog.Application.Commands;
using Catalog.Application.Repositories;
using Catalog.Application.Security;
using Catalog.Contracts.Interfaces;
using Catalog.Contracts.Models;
using Catalog.Domain.Entities;
using Catalog.Domain.ValueObjects;
using Platform.Application.Abstractions.Auditing;
using Platform.Application.Abstractions.Authorization;
using Platform.Application.Abstractions.Data;
using Platform.Application.Import;
using Platform.Core.Results;

namespace Catalog.Application.Import;

/// <summary>
/// MISS-16b (owner, 2026-12-22): imports the good rows of a product file; the wrong ones are left out. <paramref name="WarehouseId"/> takes the
/// opening stock (needed only when a new product has one); <paramref name="FileName"/> is for the audit log.
/// </summary>
public sealed record ImportProductsCommand(TableFile File, ProductImportLayout Layout, ExistingProducts Existing, Guid? WarehouseId = null, string? FileName = null);

/// <summary>What was done, row by row (for the wrong rows' file too).</summary>
public sealed record ProductImportResult(ProductImportPreview Preview, int StockedProducts)
{
    public int Added => Preview.Count(ProductImportAction.Add);
    public int Updated => Preview.Count(ProductImportAction.Update);
    public int Skipped => Preview.Count(ProductImportAction.Skip);
    public int Wrong => Preview.Count(ProductImportAction.Wrong);
}

/// <summary>
/// Everything the good rows need is saved in ONE transaction - categories, unit, products, barcodes, tax rates (Pricing) and opening stock
/// (Inventory): if any of it fails, the shop is exactly as before.
/// </summary>
public sealed class ImportProductsCommandHandler(
    ProductImportReview review,
    IProductRepository products,
    ICategoryRepository categories,
    IUnitRepository units,
    ICatalogUnitOfWork unitOfWork,
    IAuthorizationService authorization,
    IAtomicOperation? atomicOperation = null,
    IProductImportTaxRates? taxRates = null,
    IProductImportStock? stock = null,
    IBusinessEventSink? businessEvents = null)
{
    private sealed record Saved(ProductImportResult Result, IReadOnlyList<(Product Product, decimal Before)> PriceChanges);

    public async Task<Result<ProductImportResult>> HandleAsync(ImportProductsCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        // refused before a transaction is opened; the review checks the rights for updating and for each column
        var allowed = await authorization.AuthorizeAsync(CatalogCapabilities.CreateProduct, cancellationToken);
        if (allowed.IsFailure) return Result.Failure<ProductImportResult>(allowed.Error);

        var saved = atomicOperation is null
            ? await SaveAsync(command, cancellationToken)
            : await atomicOperation.ExecuteAsync(() => SaveAsync(command, cancellationToken), cancellationToken);
        if (saved.IsFailure) return Result.Failure<ProductImportResult>(saved.Error);

        // the audit log, after the commit (best effort): the import, and every changed price (FIX-05)
        var result = saved.Value.Result;
        var inv = CultureInfo.InvariantCulture;
        await businessEvents.TryRecordAsync(BusinessEvent.Create("catalog", "products.imported", "product", null,
            string.Create(inv, $"Products imported from a file: {result.Added} added, {result.Updated} updated, {result.Skipped} skipped, {result.Wrong} wrong."),
            $"file={command.FileName ?? "?"}; opening stock of {result.StockedProducts.ToString(inv)} product(s)" + (result.StockedProducts > 0 ? $" into warehouse {command.WarehouseId}" : string.Empty)));
        foreach (var (count, details) in PackPriceChanges(saved.Value.PriceChanges))
            await businessEvents.TryRecordAsync(BusinessEvent.Create("catalog", "product.price-changed", "product", null,
                string.Create(inv, $"{count} sale price(s) changed by an import."), details));
        return Result.Success(result);
    }

    /// <summary>
    /// Many price changes per audit entry: the audit log's waiting buffer is bounded (500 entries) and drops the oldest, so one entry per product
    /// would lose most of a large import's trail. Each entry's details stay within the 4000 characters the log keeps.
    /// </summary>
    private static IEnumerable<(int Count, string Details)> PackPriceChanges(IReadOnlyList<(Product Product, decimal Before)> changes)
    {
        const int most = 3900;
        var inv = CultureInfo.InvariantCulture;
        var text = new System.Text.StringBuilder();
        var count = 0;
        foreach (var (product, before) in changes)
        {
            var one = string.Create(inv, $"{product.Sku} {before:0.00} -> {product.SalePrice:0.00}");
            if (count > 0 && text.Length + 2 + one.Length > most)
            {
                yield return (count, text.ToString());
                text.Clear();
                count = 0;
            }

            if (count > 0) text.Append("; ");
            text.Append(one);
            count++;
        }

        if (count > 0) yield return (count, text.ToString());
    }

    private async Task<Result<Saved>> SaveAsync(ImportProductsCommand command, CancellationToken cancellationToken)
    {
        var reviewed = await review.RunAsync(command.File, command.Layout, command.Existing, cancellationToken);
        if (reviewed.IsFailure) return Result.Failure<Saved>(reviewed.Error);
        var (preview, shopProducts) = reviewed.Value;
        var good = preview.GoodRows.ToList();
        if (good.Count == 0) return Result.Failure<Saved>(Error.Validation("Catalog.Import.NothingToImport", "No row of the file can be imported."));
        if (preview.NotAllowed.Count > 0)
            return Result.Failure<Saved>(Error.Unauthorized("Catalog.Import.ColumnNotAllowed",
                $"You may not import: {string.Join(", ", preview.NotAllowed.Select(ProductImportTemplate.Heading))}. Leave these columns out or ask a manager."));
        if (preview.HasOpeningStock && command.WarehouseId is null)
            return Result.Failure<Saved>(Error.Validation("Catalog.Import.WarehouseMissing", "Choose the warehouse that takes the opening stock."));

        var newCategories = new Dictionary<string, CategoryId>(StringComparer.Ordinal);
        foreach (var name in preview.NewCategories)
        {
            var category = Category.Create(name, null);
            if (category.IsFailure) return Result.Failure<Saved>(category.Error);
            await categories.AddAsync(category.Value, cancellationToken);
            newCategories[name] = category.Value.Id;
        }

        UnitId? newUnit = null;
        if (preview.NewUnit is { } unitName)
        {
            var unit = Unit.Create(unitName, ProductImportText.PieceShort);
            if (unit.IsFailure) return Result.Failure<Saved>(unit.Error);
            await units.AddAsync(unit.Value, cancellationToken);
            newUnit = unit.Value.Id;
        }

        var priceChanges = new List<(Product, decimal)>();
        var rated = new List<ImportedProductTaxRate>();
        var stocked = new List<ImportedProductStock>();
        foreach (var row in good)
        {
            var values = row.Values;
            var categoryId = values.CategoryId is { } c ? new CategoryId(c) : values.Category is { } name ? newCategories[name] : (CategoryId?)null;
            var unitId = values.UnitId is { } u ? new UnitId(u) : values.Unit is not null ? newUnit : null;

            Product product;
            if (row.Action == ProductImportAction.Add)
            {
                var created = Product.Create(values.Sku, values.Name!, categoryId!.Value, unitId!.Value, values.Price!.Value, values.Cost);
                if (created.IsFailure) return Failed(row, created.Error);
                product = created.Value;
            }
            else
            {
                product = shopProducts[row.ExistingProductId!.Value];
                var before = product.SalePrice;
                var updated = product.Update(values.Name ?? product.Name, categoryId ?? product.CategoryId, unitId ?? product.UnitId, values.Price ?? product.SalePrice,
                    values.Cost ?? product.CostPrice, product.Description);
                if (updated.IsFailure) return Failed(row, updated.Error);
                if (product.SalePrice != before) priceChanges.Add((product, before));
            }

            if (values.ReorderLevel is { } level && product.SetReorderLevel(level) is { IsFailure: true } refused) return Failed(row, refused.Error);
            if (values.Barcode is { } barcode && !product.Barcodes.Any(b => b.Value.Equals(barcode, StringComparison.OrdinalIgnoreCase))
                && product.AssignBarcode(barcode, BarcodeFormats.Guess(barcode)) is { IsFailure: true } unassigned) return Failed(row, unassigned.Error);
            if (row.Action == ProductImportAction.Add) await products.AddAsync(product, cancellationToken);   // with its barcode

            if (values.TaxRate is { } tax) rated.Add(new ImportedProductTaxRate(product.Id.Value, tax.TaxRateId));
            if (values.OpeningStock is { } quantity) stocked.Add(new ImportedProductStock(product.Id.Value, quantity));
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);

        if (rated.Count > 0 && await taxRates!.AssignAsync(rated, cancellationToken) is { IsSuccess: false } notRated) return StepFailed(notRated);
        if (stocked.Count > 0 && await stock!.ReceiveAsync(command.WarehouseId!.Value, stocked, cancellationToken) is { IsSuccess: false } notStocked) return StepFailed(notStocked);
        return Result.Success(new Saved(new ProductImportResult(preview, stocked.Count), priceChanges));
    }

    private static Result<Saved> Failed(ProductImportRow row, Error error)
        => Result.Failure<Saved>(Error.Failure("Catalog.Import.RowFailed", $"Row {row.Number.ToString(CultureInfo.CurrentCulture)} could not be imported: {error.Description} Nothing was imported."));

    private static Result<Saved> StepFailed(ProductImportStep step)
        => Result.Failure<Saved>(Error.Failure("Catalog.Import.StepFailed", $"[{step.ErrorCode}] {step.ErrorMessage} Nothing was imported."));
}

/// <summary>
/// MISS-16b (owner, 2026-12-22): the wrong rows as a workbook to correct and import again - the file's own headings and cells as they were, and
/// what is wrong at the end of each row.
/// </summary>
public static class ProductImportWrongRows
{
    /// <summary>Null when no row is wrong.</summary>
    public static byte[]? Create(TableFile file, ProductImportLayout layout, ProductImportPreview preview)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(preview);
        var wrong = preview.Rows.Where(r => r.Action == ProductImportAction.Wrong).ToDictionary(r => r.Number);
        if (wrong.Count == 0) return null;

        var header = file.Rows[layout.HeaderIndex];
        var rows = file.Rows.Skip(layout.HeaderIndex + 1).Where(r => wrong.ContainsKey(r.Number)).ToList();
        var width = Math.Max(header.Cells.Count, rows.Max(r => r.Cells.Count));
        var book = new Platform.Application.Export.XlsxWorkbook();
        var sheet = book.AddSheet(ProductImportText.WrongSheet, [.. Enumerable.Range(0, width).Select(header.Cell), ProductImportText.WrongColumn],
            ProductImportTemplate.Language.TextInfo.IsRightToLeft, Enumerable.Range(0, width).ToList());   // kept as typed: a code keeps its zeros
        foreach (var row in rows)
            book.AddRow(sheet, [.. Enumerable.Range(0, width).Select(i => row.Cell(i) is { Length: > 0 } text ? text : null), string.Join(" ", wrong[row.Number].Problems.Select(p => p.Describe()))]);
        return book.ToBytes();
    }
}
