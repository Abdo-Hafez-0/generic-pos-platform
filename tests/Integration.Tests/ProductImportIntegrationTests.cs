using System.Text;
using Catalog.Application.Import;
using Microsoft.Extensions.DependencyInjection;
using Platform.Application.Import;
using Pricing.Application.Commands;
using static Integration.Tests.FailureTestKit;

namespace Integration.Tests;

/// <summary>
/// MISS-16 on the real host and the real SQLite file: a product file is checked against the real catalogue and Pricing's tax rates, and imported
/// with its tax rates and opening stock in one transaction - Catalog, Pricing and Inventory joined only through Catalog's contracts.
/// </summary>
[Collection(HostCollection.Name)]
public sealed class ProductImportIntegrationTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public async Task A_file_names_the_shops_products_and_the_tax_rates_in_use()
    {
        await using var host = await IntegrationHost.StartAllAsync();
        var cola = await CreateShopAsync(host.Services, "COLA-1", "Cola", salePrice: 2.5m, stock: 10m);
        using var scope = host.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var standard = (await sp.GetRequiredService<CreateTaxRateCommandHandler>().HandleAsync(new CreateTaxRateCommand("STD", "Standard VAT", 0.14m))).Value;
        var old = (await sp.GetRequiredService<CreateTaxRateCommandHandler>().HandleAsync(new CreateTaxRateCommand("OLD", "Old VAT", 0.10m))).Value;
        Assert.True((await sp.GetRequiredService<DeactivateTaxRateCommandHandler>().HandleAsync(new DeactivateTaxRateCommand(old))).IsSuccess);

        var file = TableFileReader.Read(Encoding.UTF8.GetBytes("Name,Price,SKU,VAT\nCola,3,COLA-1,14%\nTea,2,TEA-1,14%\nMilk,2,MILK-1,10%")).Value;
        var rows = (await sp.GetRequiredService<CheckProductImportQueryHandler>().HandleAsync(new CheckProductImportQuery(file, ProductImportColumns.Guess(file), ExistingProducts.Skip))).Value.Rows;

        Assert.Equal([ProductImportAction.Skip, ProductImportAction.Add, ProductImportAction.Wrong], rows.Select(r => r.Action));
        Assert.Equal(cola.ProductId, rows[0].ExistingProductId);
        Assert.Equal(standard, rows[1].Values.TaxRate!.TaxRateId);
        Assert.Equal(ProductImportProblemKind.TaxRateUnknown, Assert.Single(rows[2].Problems).Kind);   // no longer in use
    }

    private static ImportProductsCommand Import(string csv, Guid? warehouse, ExistingProducts existing = ExistingProducts.Skip)
    {
        var file = TableFileReader.Read(Encoding.UTF8.GetBytes(csv)).Value;
        return new ImportProductsCommand(file, ProductImportColumns.Guess(file), existing, warehouse, "list.csv");
    }

    private static async Task<Platform.Core.Results.Result<ProductImportResult>> RunAsync(IntegrationHost host, ImportProductsCommand command)
    {
        using var scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ImportProductsCommandHandler>().HandleAsync(command);
    }

    private static async Task<Guid> TaxRateAsync(IntegrationHost host, string code, decimal rate)
    {
        using var scope = host.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<CreateTaxRateCommandHandler>().HandleAsync(new CreateTaxRateCommand(code, code, rate))).Value;
    }

    private static async Task<string> CountsAsync(IntegrationHost host)
    {
        var counts = new List<long>();
        foreach (var table in new[] { "cat_Products", "cat_Barcodes", "cat_Categories", "cat_Units", "pri_ProductTaxRates", "inv_StockItems", "inv_StockMovements", "inv_InventoryBalances" })
            counts.Add(await CountAsync(host, table));
        return string.Join(",", counts);
    }

    [Fact]
    public async Task An_import_brings_products_tax_rates_and_opening_stock_and_the_products_sell()
    {
        await using var host = await IntegrationHost.StartAllAsync();
        var cola = await CreateShopAsync(host.Services, "COLA-1", "Cola", salePrice: 2.5m, stock: 10m);
        await TaxRateAsync(host, "STD", 0.14m);
        var zero = await TaxRateAsync(host, "ZERO", 0m);

        const string csv = "Name,Price,SKU,Category,Tax,Stock\nCola,3,COLA-1,,ZERO,99\nBread,1.5,BREAD-1,Bakery,ZERO,24.5\nTea,5,TEA-1,,,\n";
        Assert.Equal("Catalog.Import.WarehouseMissing", (await RunAsync(host, Import(csv, null, ExistingProducts.Update))).Error.Code);
        var done = await RunAsync(host, Import(csv, cola.WarehouseId, ExistingProducts.Update));
        Assert.True(done.IsSuccess, done.IsFailure ? done.Error.Description : null);
        Assert.Equal((2, 1, 1), (done.Value.Added, done.Value.Updated, done.Value.StockedProducts));

        using var scope = host.Services.CreateScope();
        var lookup = scope.ServiceProvider.GetRequiredService<Catalog.Contracts.Interfaces.IProductLookup>();
        var bread = (await lookup.FindBySkuAsync("BREAD-1"))!.ProductId;
        var tea = (await lookup.FindBySkuAsync("TEA-1"))!.ProductId;
        Assert.Equal(24.5m, await OnHandAsync(host, bread));
        Assert.Equal(10m, await OnHandAsync(host, cola.ProductId));   // the file said 99: an import never changes the stock of a product in the shop
        var tax = scope.ServiceProvider.GetRequiredService<Pricing.Contracts.Interfaces.ITaxRateResolver>();
        Assert.Equal(zero, (await tax.ResolveAsync(bread)).TaxRateId);
        Assert.Equal(zero, (await tax.ResolveAsync(cola.ProductId)).TaxRateId);
        Assert.Equal("STD", (await tax.ResolveAsync(tea)).Code);   // left out: the shop's usual rate

        var (_, cart) = await OpenCartAsync(host.Services, cola, 2m, "BREAD-1");
        Assert.True((await CheckoutAsync(host.Services, cart)).IsSuccess);
        Assert.Equal(22.5m, await OnHandAsync(host, bread));

        // the audit log (written in the background after the commit): the import, and the changed price
        await WaitForAuditAsync(host, "Action = 'product.price-changed' AND Details LIKE '%COLA-1 2.50 -> 3.00%'");
        Assert.Equal(1L, await CountAsync(host, "aud_AuditEntries", "Action = 'products.imported'"));
        Assert.Equal(1L, await CountAsync(host, "aud_AuditEntries", "Action = 'product.price-changed'"));
    }

    [Theory]
    [InlineData("cat_Categories")]
    [InlineData("cat_Products")]
    [InlineData("cat_Barcodes")]
    [InlineData("pri_ProductTaxRates")]   // after the products were written
    [InlineData("inv_StockItems")]        // after the tax rates too
    [InlineData("inv_InventoryBalances")] // the last write
    public async Task A_failure_at_any_step_leaves_the_shop_as_it_was_and_the_retry_works(string table)
    {
        await using var host = await IntegrationHost.StartAllAsync();
        var cola = await CreateShopAsync(host.Services, "COLA-1", "Cola", salePrice: 2.5m, stock: 10m);
        await TaxRateAsync(host, "STD", 0.14m);
        var before = await CountsAsync(host);
        var command = Import("Name,Price,Barcode,Category,Tax,Stock,SKU\nBread,1,6291000000099,Bakery,STD,5,\nCola,9,,,,,COLA-1", cola.WarehouseId, ExistingProducts.Update);

        await using (await FailInsertsAsync(host, table))
        {
            try { Assert.True((await RunAsync(host, command)).IsFailure); }
            catch (Microsoft.EntityFrameworkCore.DbUpdateException) { /* Catalog's own write: the screens' action runner tells it plainly */ }

            Assert.Equal(before, await CountsAsync(host));
            Assert.Equal(1L, await CountAsync(host, "cat_Products", "SKU = 'COLA-1' AND CAST(SalePrice AS REAL) = 2.5"));   // the update went back too
        }

        var retried = await RunAsync(host, command);
        Assert.True(retried.IsSuccess, retried.IsFailure ? retried.Error.Description : null);
        Assert.Equal((1, 1), (retried.Value.Added, retried.Value.Updated));
    }

    [Fact]
    public async Task Five_thousand_products_are_imported_and_updated_in_reasonable_time()
    {
        await using var host = await IntegrationHost.StartAllAsync();
        var cola = await CreateShopAsync(host.Services);
        await TaxRateAsync(host, "STD", 0.14m);
        string List(decimal price) => "Name,Price,Barcode,Category,Tax,Stock\n" + string.Concat(Enumerable.Range(1, 5000).Select(i => $"Product {i},{price},{7000000000000 + i},Group {i % 40},14%,{i % 50 + 1}\n"));

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var added = await RunAsync(host, Import(List(5m), cola.WarehouseId));
        Assert.Equal((5000, 5000), (added.Value.Added, added.Value.StockedProducts));
        var adding = clock.Elapsed;
        clock.Restart();
        Assert.Equal(5000, (await RunAsync(host, Import(List(6m), null, ExistingProducts.Update))).Value.Updated);   // every price changed and audited

        Assert.True(adding < TimeSpan.FromSeconds(60), $"adding took {adding}");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), $"updating took {clock.Elapsed}");

        // not one of the 5000 price changes is missing from the audit log (its waiting buffer holds only 500 entries)
        await WaitForAuditAsync(host, "Action = 'product.price-changed' AND Details LIKE '%7000000005000 %'");
        Assert.Equal(5000L, Convert.ToInt64(await ScalarAsync(host,
            "SELECT SUM((LENGTH(Details) - LENGTH(REPLACE(Details, ' -> ', ''))) / 4) FROM aud_AuditEntries WHERE Action = 'product.price-changed'"), System.Globalization.CultureInfo.InvariantCulture));
        output.WriteLine($"added in {adding.TotalSeconds:0.0} s, updated in {clock.Elapsed.TotalSeconds:0.0} s");
    }
}
