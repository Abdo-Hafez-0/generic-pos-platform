using Catalog.Contracts.Interfaces;
using Catalog.Contracts.Models;
using Pricing.Contracts.Interfaces;
using Pricing.Contracts.Models;
using POS.Application.Queries;
using POS.Application.Security;
using Tests.Common.Security;

namespace POS.Tests.Application;

/// <summary>MISS-14a: the till's suggestions - for anyone who may sell, from 2 characters, at the till's price.</summary>
public sealed class SuggestProductsTests
{
    private sealed class Search(params ProductSuggestion[] found) : IProductSearch
    {
        public List<(string Text, int Limit)> Asked { get; } = [];

        public Task<IReadOnlyList<ProductSuggestion>> SearchAsync(string text, int limit = 8, CancellationToken cancellationToken = default)
        {
            Asked.Add((text, limit));
            return Task.FromResult<IReadOnlyList<ProductSuggestion>>(found);
        }
    }

    private sealed class Prices(Guid product, decimal amount) : IPriceResolver
    {
        public Task<PriceResolutionResult> ResolveAsync(Guid productId, decimal quantity, DateTime? at = null, Guid? priceListId = null, CancellationToken cancellationToken = default)
            => Task.FromResult(productId == product && quantity == 1m ? new PriceResolutionResult(true, amount, Guid.NewGuid(), Guid.NewGuid(), "DEFAULT") : PriceResolutionResult.None);
    }

    private static readonly ProductSuggestion Cola = new(Guid.NewGuid(), "COLA-1", "Cola", "400638", 2.5m, "pc");
    private static readonly ProductSuggestion Water = new(Guid.NewGuid(), "WATER-1", "Water", null, 1m, "pc");

    [Fact]
    public async Task Suggestions_are_shown_at_the_tills_price_the_pricing_module_first()
    {
        var search = new Search(Cola, Water);
        var handler = new SuggestProductsQueryHandler(new ScriptedAuthorizationService(POSCapabilities.CreateSale), search, new Prices(Cola.ProductId, 2.25m));

        var found = await handler.HandleAsync(new SuggestProductsQuery("  co "));

        Assert.Equal([("co", SuggestProductsQueryHandler.Limit)], search.Asked);
        Assert.Equal([2.25m, 1m], found.Value.Select(s => s.Price));   // a price list wins; else the catalogue's
        Assert.Equal(("COLA-1", "Cola", "400638", "pc"), (found.Value[0].Sku, found.Value[0].Name, found.Value[0].Barcode, found.Value[0].UnitAbbreviation));
    }

    [Fact]
    public async Task One_character_or_no_catalogue_suggests_nothing_and_selling_is_required()
    {
        var search = new Search(Cola);

        Assert.Empty((await new SuggestProductsQueryHandler(new ScriptedAuthorizationService(POSCapabilities.CreateSale), search).HandleAsync(new SuggestProductsQuery("c"))).Value);
        Assert.Empty(search.Asked);
        Assert.Empty((await new SuggestProductsQueryHandler(new ScriptedAuthorizationService(POSCapabilities.CreateSale)).HandleAsync(new SuggestProductsQuery("cola"))).Value);
        Assert.True((await new SuggestProductsQueryHandler(new ScriptedAuthorizationService(), search).HandleAsync(new SuggestProductsQuery("cola"))).IsFailure);
    }
}
