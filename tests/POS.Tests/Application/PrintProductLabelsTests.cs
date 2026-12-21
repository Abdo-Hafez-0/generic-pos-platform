using Catalog.Contracts.Models;
using Pricing.Contracts.Interfaces;
using Platform.Application.Abstractions.Hardware;
using Pricing.Contracts.Models;
using POS.Application.Devices;
using POS.Application.Security;
using Tests.Common.Hardware;
using Tests.Common.Security;

namespace POS.Tests.Application;

/// <summary>MISS-15: labels for several products - the till's price, the first barcode or the SKU, copies per product.</summary>
public sealed class PrintProductLabelsTests
{
    private sealed class Prices(Guid product, decimal amount) : IPriceResolver
    {
        public Task<PriceResolutionResult> ResolveAsync(Guid productId, decimal quantity, DateTime? at = null, Guid? priceListId = null, CancellationToken cancellationToken = default)
            => Task.FromResult(productId == product ? new PriceResolutionResult(true, amount, Guid.NewGuid(), Guid.NewGuid(), "DEFAULT") : PriceResolutionResult.None);
    }

    private sealed class Catalog : global::Catalog.Contracts.Interfaces.IProductLookup
    {
        public Dictionary<Guid, ProductLookupResult> Known { get; } = [];

        public Guid Add(string sku, string name, decimal price, params string[] barcodes)
        {
            var id = Guid.NewGuid();
            Known[id] = new ProductLookupResult(id, sku, name, null, Guid.NewGuid(), "Cat", Guid.NewGuid(), "Each", "ea", price, null, ProductStatusContract.Active) { Barcodes = barcodes };
            return id;
        }

        public Task<ProductLookupResult?> FindByIdAsync(Guid productId, CancellationToken cancellationToken = default) => Task.FromResult(Known.GetValueOrDefault(productId));
        public Task<ProductLookupResult?> FindBySkuAsync(string sku, CancellationToken cancellationToken = default) => Task.FromResult(Known.Values.FirstOrDefault(p => p.Sku == sku));
    }

    private static ScriptedAuthorizationService MayPrint() => new(POSCapabilities.PrintLabel);

    [Fact]
    public async Task Each_label_has_the_name_the_tills_price_and_the_first_barcode_or_the_sku()
    {
        var catalog = new Catalog();
        var cola = catalog.Add("COLA-1", "Cola", 2.5m, "4006381333931", "5000000000001");
        var rice = catalog.Add("RICE-5", "Rice 5kg", 40m);
        var printer = new FakeLabelPrinter();
        var handler = new PrintProductLabelsCommandHandler(catalog, MayPrint(), new Prices(cola, 2.25m), printer);

        var printed = await handler.HandleAsync(new PrintProductLabelsCommand([new(cola, 3), new(rice, 1), new(Guid.NewGuid(), 0)]));

        Assert.True(printed.IsSuccess, printed.IsFailure ? printed.Error.Description : null);
        Assert.Equal((2, 4), printed.Value);
        Assert.Equal([new LabelDocument("Cola", "4006381333931", 2.25m, 3), new LabelDocument("Rice 5kg", "RICE-5", 40m, 1)], printer.Printed);
        Assert.True(await handler.CanPrintAsync());
    }

    [Fact]
    public async Task An_unknown_product_prints_nothing_and_a_device_problem_says_how_far_it_got()
    {
        var catalog = new Catalog();
        var cola = catalog.Add("COLA-1", "Cola", 2.5m);
        var rice = catalog.Add("RICE-5", "Rice", 40m);
        var printer = new FakeLabelPrinter();
        var handler = new PrintProductLabelsCommandHandler(catalog, MayPrint(), null, printer);

        Assert.Equal("POS.Labels.ProductNotFound", (await handler.HandleAsync(new PrintProductLabelsCommand([new(cola, 1), new(Guid.NewGuid(), 1)]))).Error.Code);
        Assert.Empty(printer.Printed);

        printer.Mode = FakeMode.Unavailable;
        var failed = await handler.HandleAsync(new PrintProductLabelsCommand([new(cola, 1), new(rice, 1)]));
        Assert.True(failed.IsFailure);
        Assert.Empty(printer.Printed);
    }

    [Fact]
    public async Task Limits_permission_and_no_printer()
    {
        var catalog = new Catalog();
        var cola = catalog.Add("COLA-1", "Cola", 2.5m);

        Assert.Equal("POS.Labels.NothingToPrint", (await new PrintProductLabelsCommandHandler(catalog, MayPrint(), null, new FakeLabelPrinter()).HandleAsync(new PrintProductLabelsCommand([]))).Error.Code);
        Assert.Equal("POS.Labels.TooManyCopies", (await new PrintProductLabelsCommandHandler(catalog, MayPrint(), null, new FakeLabelPrinter()).HandleAsync(new PrintProductLabelsCommand([new(cola, 101)]))).Error.Code);
        Assert.True((await new PrintProductLabelsCommandHandler(catalog, new ScriptedAuthorizationService(), null, new FakeLabelPrinter()).HandleAsync(new PrintProductLabelsCommand([new(cola, 1)]))).IsFailure);
        Assert.True((await new PrintProductLabelsCommandHandler(catalog, MayPrint()).HandleAsync(new PrintProductLabelsCommand([new(cola, 1)]))).IsFailure);

        Assert.False(await new PrintProductLabelsCommandHandler(catalog, MayPrint()).CanPrintAsync());
        Assert.False(await new PrintProductLabelsCommandHandler(catalog, new ScriptedAuthorizationService(), null, new FakeLabelPrinter()).CanPrintAsync());
        Assert.False(await new PrintProductLabelsCommandHandler(catalog, MayPrint(), null, new FakeLabelPrinter { Mode = FakeMode.NotConfigured }).CanPrintAsync());
    }
}
