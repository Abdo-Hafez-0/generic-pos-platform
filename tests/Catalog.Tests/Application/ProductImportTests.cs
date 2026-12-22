using System.Text;
using Catalog.Application.Commands;
using Catalog.Application.Import;
using Catalog.Application.Repositories;
using Catalog.Application.Security;
using Catalog.Contracts.Interfaces;
using Catalog.Contracts.Models;
using Catalog.Domain.Enums;
using Microsoft.Extensions.DependencyInjection;
using Platform.Application.Import;
using Tests.Common.Security;

namespace Catalog.Tests.Application;

/// <summary>MISS-16b (owner's choices 2026-12-22): the good rows saved, products in the shop skipped or updated, rights per column, and the wrong rows as a file.</summary>
public sealed class ProductImportTests
{
    private static TableFile File(string csv) => TableFileReader.Read(Encoding.UTF8.GetBytes(csv)).Value;

    private static ImportProductsCommand Import(string csv, ExistingProducts existing = ExistingProducts.Skip)
        => new(File(csv), ProductImportColumns.Guess(File(csv)), existing, FileName: "list.csv");

    /// <summary>One product in the shop: COLA-1, 2.50, cost 2, barcode ...013, with a description.</summary>
    private static async Task<Guid> ColaAsync(IServiceProvider sp)
    {
        var category = (await sp.GetRequiredService<CreateCategoryCommandHandler>().HandleAsync(new CreateCategoryCommand("Drinks"))).Value.Value;
        var unit = (await sp.GetRequiredService<CreateUnitCommandHandler>().HandleAsync(new CreateUnitCommand("Piece", "pc"))).Value.Value;
        var cola = (await sp.GetRequiredService<CreateProductCommandHandler>().HandleAsync(new CreateProductCommand("COLA-1", "Cola", category, unit, 2.5m, 2m, "Cold"))).Value.Value;
        Assert.True((await sp.GetRequiredService<AssignBarcodeCommandHandler>().HandleAsync(new AssignBarcodeCommand(cola, "6291000000013"))).IsSuccess);
        return cola;
    }

    [Fact]
    public async Task Good_rows_fill_an_empty_shop_and_wrong_rows_stay_out()
    {
        await using var db = await CatalogTestDatabase.CreateAsync();
        using (var scope = db.CreateScope())
        {
            var done = await scope.ServiceProvider.GetRequiredService<ImportProductsCommandHandler>()
                .HandleAsync(Import("Name,Price,SKU,Barcode,Category,Cost,Reorder level\nTea,5,tea-1,6291000000020,Hot drinks,3.5,10\nMilk,7,,,,,\nBad,x,,,Toys,,"));
            Assert.True(done.IsSuccess, done.IsFailure ? done.Error.Description : null);
            Assert.Equal((2, 0, 0, 1), (done.Value.Added, done.Value.Updated, done.Value.Skipped, done.Value.Wrong));
        }

        using var after = db.CreateScope();
        var products = await after.ServiceProvider.GetRequiredService<IProductRepository>().GetAllAsync();
        var categories = (await after.ServiceProvider.GetRequiredService<ICategoryRepository>().GetAllActiveAsync()).ToDictionary(c => c.Id, c => c.Name);
        var unit = Assert.Single(await after.ServiceProvider.GetRequiredService<IUnitRepository>().GetAllActiveAsync());
        Assert.Equal(["Milk", "Tea"], products.Select(p => p.Name));
        var (milk, tea) = (products[0], products[1]);
        Assert.Equal(("TEA-1", 5m, 3.5m, 10m, "Hot drinks"), (tea.Sku, tea.SalePrice, tea.CostPrice, tea.ReorderLevel, categories[tea.CategoryId]));
        Assert.Equal(("6291000000020", BarcodeFormat.EAN13), (Assert.Single(tea.Barcodes).Value, tea.Barcodes[0].Format));
        Assert.Equal(("P-00001", ProductImportText.GeneralCategoryName, ProductImportText.PieceName), (milk.Sku, categories[milk.CategoryId], unit.Name));
        Assert.Equal(2, categories.Count);   // not the wrong row's "Toys"
    }

    [Fact]
    public async Task Skipping_changes_nothing_and_updating_changes_only_what_is_filled_in()
    {
        await using var db = await CatalogTestDatabase.CreateAsync();
        Guid cola;
        using (var scope = db.CreateScope())
        {
            cola = await ColaAsync(scope.ServiceProvider);
            var import = scope.ServiceProvider.GetRequiredService<ImportProductsCommandHandler>();
            var skipped = (await import.HandleAsync(Import("Name,Price,SKU\nCola new,9,COLA-1\nTea,1,TEA-1"))).Value;
            Assert.Equal((1, 1), (skipped.Added, skipped.Skipped));
            Assert.Equal("Catalog.Import.NothingToImport", (await import.HandleAsync(Import("Name,Price,SKU\nCola new,9,COLA-1"))).Error.Code);
        }

        using (var scope = db.CreateScope())
        {
            Assert.Equal(("Cola", 2.5m), ((await scope.ServiceProvider.GetRequiredService<IProductLookup>().FindByIdAsync(cola))!.Name, 2.5m));
            var updated = await scope.ServiceProvider.GetRequiredService<ImportProductsCommandHandler>()
                .HandleAsync(Import("Name,Price,SKU,Barcode,Category,Opening stock\n,3,COLA-1,6291000000099,,40", ExistingProducts.Update));
            Assert.True(updated.IsSuccess, updated.IsFailure ? updated.Error.Description : null);
            Assert.Equal((1, 0), (updated.Value.Updated, updated.Value.StockedProducts));   // its stock is left alone, so no warehouse is asked for
        }

        using var after = db.CreateScope();
        var product = (await after.ServiceProvider.GetRequiredService<IProductRepository>().GetBySkuAsync("COLA-1"))!;
        Assert.Equal(("Cola", 3m, 2m, "Cold"), (product.Name, product.SalePrice, product.CostPrice, product.Description));
        Assert.Equal(["6291000000013", "6291000000099"], product.Barcodes.Select(b => b.Value).Order());   // a new barcode is added to the old one
    }

    [Fact]
    public async Task The_wrong_rows_file_is_corrected_and_imported_again()
    {
        await using var db = await CatalogTestDatabase.CreateAsync();
        using var scope = db.CreateScope();
        var command = Import("Shop list\nCode,Product name,Price,Note\n001,Tea,5,\n002,Milk,,ask Ali\n003,,x,");
        var result = (await scope.ServiceProvider.GetRequiredService<ImportProductsCommandHandler>().HandleAsync(command)).Value;

        var file = TableFileReader.Read(ProductImportWrongRows.Create(command.File, command.Layout, result.Preview)!).Value;
        Assert.Equal(["Code", "Product name", "Price", "Note", ProductImportText.WrongColumn], file.Rows[0].Cells);
        Assert.Equal(["002", "Milk", "", "ask Ali", ProductImportText.ProblemPriceMissing], file.Rows[1].Cells);   // the code keeps its zeros
        Assert.Equal(string.Join(" ", ProductImportText.ProblemNameMissing, string.Format(ProductImportText.ProblemPriceInvalid, "x")), file.Rows[2].Cell(4));

        var corrected = new TableFile([file.Rows[0], new TableRow(2, ["002", "Milk", "7", "ask Ali", ProductImportText.ProblemPriceMissing])]);
        var again = await scope.ServiceProvider.GetRequiredService<ImportProductsCommandHandler>().HandleAsync(new(corrected, ProductImportColumns.Guess(corrected), ExistingProducts.Skip));
        Assert.Equal(1, again.Value.Added);
        Assert.Null(ProductImportWrongRows.Create(corrected, ProductImportColumns.Guess(corrected), again.Value.Preview));
    }

    // ---- rights

    private sealed class Rates(bool can) : IProductImportTaxRates
    {
        public Task<IReadOnlyList<ImportTaxRate>> ListAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ImportTaxRate>>([new(Guid.NewGuid(), "STD", "Standard", 0.14m)]);
        public Task<bool> CanAssignAsync(CancellationToken cancellationToken = default) => Task.FromResult(can);
        public Task<ProductImportStep> AssignAsync(IReadOnlyList<ImportedProductTaxRate> products, CancellationToken cancellationToken = default) => Task.FromResult(ProductImportStep.Success);
    }

    private sealed class Stock(bool can) : IProductImportStock
    {
        public Task<IReadOnlyList<ImportWarehouse>> ListWarehousesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ImportWarehouse>>([]);
        public Task<bool> CanReceiveAsync(CancellationToken cancellationToken = default) => Task.FromResult(can);
        public Task<ProductImportStep> ReceiveAsync(Guid warehouseId, IReadOnlyList<ImportedProductStock> products, CancellationToken cancellationToken = default) => Task.FromResult(ProductImportStep.Success);
    }

    [Fact]
    public async Task Each_column_needs_the_right_its_own_screen_needs()
    {
        await using var db = await CatalogTestDatabase.CreateAsync(new ScriptedAuthorizationService(CatalogCapabilities.CreateProduct, CatalogCapabilities.EditProduct));
        using var scope = db.CreateScope();
        var sp = scope.ServiceProvider;
        async Task<IReadOnlyList<ProductImportColumn>> Missing(string csv, bool can)
            => (await ActivatorUtilities.CreateInstance<ProductImportReview>(sp, new Rates(can), new Stock(can))
                .RunAsync(File(csv), ProductImportColumns.Guess(File(csv)), ExistingProducts.Update, default)).Value.Preview.NotAllowed;

        const string full = "Name,Price,Category,Tax,Stock\nTea,5,Hot drinks,14%,3";
        Assert.Equal([ProductImportColumn.Category, ProductImportColumn.Unit, ProductImportColumn.TaxRate, ProductImportColumn.OpeningStock], await Missing(full, can: false));
        Assert.Equal([ProductImportColumn.Category, ProductImportColumn.Unit], await Missing(full, can: true));

        var refused = await sp.GetRequiredService<ImportProductsCommandHandler>().HandleAsync(Import("Name,Price\nTea,5"));
        Assert.Equal("Catalog.Import.ColumnNotAllowed", refused.Error.Code);   // a new shop's "General" and "Piece" are a manager's to add
        Assert.Empty(await sp.GetRequiredService<IProductRepository>().GetAllAsync());
    }

    [Fact]
    public async Task Without_the_stock_module_a_file_with_stock_is_refused_before_anything_is_saved()
    {
        await using var db = await CatalogTestDatabase.CreateAsync();
        using var scope = db.CreateScope();
        var refused = await scope.ServiceProvider.GetRequiredService<ImportProductsCommandHandler>().HandleAsync(Import("Name,Price,Stock\nTea,5,3"));
        Assert.Equal("Catalog.Import.ColumnNotAllowed", refused.Error.Code);
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IProductRepository>().GetAllAsync());
    }
}
