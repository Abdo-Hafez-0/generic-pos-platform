using System.Text;
using Catalog.Application.Import;
using Microsoft.Extensions.DependencyInjection;
using Platform.Application.Import;
using Pricing.Application.Commands;
using static Integration.Tests.FailureTestKit;

namespace Integration.Tests;

/// <summary>MISS-16a on the real host: a product file is checked against the real catalogue and Pricing's tax rates, joined only through Catalog's contract.</summary>
[Collection(HostCollection.Name)]
public sealed class ProductImportIntegrationTests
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
}
