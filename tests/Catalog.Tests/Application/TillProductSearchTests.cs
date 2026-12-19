using Catalog.Application.Commands;
using Catalog.Application.Queries;
using Catalog.Contracts.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace Catalog.Tests.Application;

/// <summary>MISS-14a: the till's search as you type - by name, SKU or barcode, with similar spellings, best first.</summary>
public sealed class TillProductSearchTests
{
    [Theory]
    [InlineData("أحمد", "احمد")]
    [InlineData("إبريق", "ابريق")]
    [InlineData("عصيرة", "عصيره")]
    [InlineData("مستشفى", "مستشفي")]
    [InlineData("مُعَلَّبَات", "معلبات")]
    [InlineData("كــولا", "كولا")]
    [InlineData("COLA ٣٣٠", "cola 330")]
    public void Arabic_letter_variants_case_and_digits_are_made_alike(string typed, string expected)
        => Assert.Equal(expected, ProductSearchMatcher.Normalize(typed));

    [Theory]
    [InlineData("4006381333931", 0)]   // the barcode exactly
    [InlineData("COLA-330", 0)]        // the SKU exactly, whatever the case
    [InlineData("cola-3", 1)]          // the SKU starts with it
    [InlineData("400638", 1)]          // a barcode starts with it
    [InlineData("coca", 2)]            // the name starts with it
    [InlineData("cola can", 3)]        // each word starts a word of the name
    [InlineData("ola", 4)]             // inside the name
    [InlineData("cocacola", null)]
    [InlineData("cloa", 5)]            // two neighbours swapped (4 letters: one mistake allowed)
    [InlineData("colla", 5)]           // one letter too many
    [InlineData("pepsi", null)]
    public void A_product_is_ranked_by_how_well_it_matches(string typed, int? rank)
        => Assert.Equal(rank, ProductSearchMatcher.Rank(typed, "COLA-330", "Coca Cola Can 330ml", ["4006381333931"]));

    [Theory]
    [InlineData("milk", "milk", true)]
    [InlineData("mlik", "milk", true)]     // swapped neighbours
    [InlineData("mik", "milk", true)]      // one missing
    [InlineData("millk", "milk", true)]    // one extra
    [InlineData("mulk", "milk", true)]     // one changed
    [InlineData("mukl", "milk", false)]
    [InlineData("silky", "milk", false)]
    public void One_edit_away(string a, string b, bool expected) => Assert.Equal(expected, ProductSearchMatcher.OneEditAway(a, b));

    [Fact]
    public void Short_words_need_the_right_spelling()
        => Assert.Null(ProductSearchMatcher.Rank("tae", "T-1", "Tea", []));   // 3 letters: no letter may be wrong

    [Fact]
    public async Task The_search_finds_active_products_by_name_sku_or_barcode_best_first_with_their_price_and_unit()
    {
        await using var db = await CatalogTestDatabase.CreateAsync();
        using var scope = db.CreateScope();
        var sp = scope.ServiceProvider;
        var category = (await sp.GetRequiredService<CreateCategoryCommandHandler>().HandleAsync(new CreateCategoryCommand("Drinks"))).Value.Value;
        var unit = (await sp.GetRequiredService<CreateUnitCommandHandler>().HandleAsync(new CreateUnitCommand("Piece", "pc"))).Value.Value;
        var create = sp.GetRequiredService<CreateProductCommandHandler>();
        var cola = (await create.HandleAsync(new CreateProductCommand("COLA-1", "Cola Can", category, unit, 2.5m))).Value.Value;
        var zero = (await create.HandleAsync(new CreateProductCommand("COLA-2", "Cola Zero", category, unit, 2.75m))).Value.Value;
        var choco = (await create.HandleAsync(new CreateProductCommand("CHOC-1", "Hot Chocolate", category, unit, 4m))).Value.Value;
        var juice = (await create.HandleAsync(new CreateProductCommand("JUICE-1", "عصير برتقال", category, unit, 6m))).Value.Value;
        var gone = (await create.HandleAsync(new CreateProductCommand("COLA-OLD", "Cola Old", category, unit, 1m))).Value.Value;
        Assert.True((await sp.GetRequiredService<AssignBarcodeCommandHandler>().HandleAsync(new AssignBarcodeCommand(cola, "4006381333931"))).IsSuccess);
        Assert.True((await sp.GetRequiredService<DeactivateProductCommandHandler>().HandleAsync(new DeactivateProductCommand(gone))).IsSuccess);
        var search = sp.GetRequiredService<IProductSearch>();

        var colas = await search.SearchAsync("cola");
        Assert.Equal([cola, zero, choco], colas.Select(p => p.ProductId));     // names starting with it first; "chocolate" holds it; the inactive one is left out
        Assert.Equal(("COLA-1", "Cola Can", "4006381333931", 2.5m, "pc"), (colas[0].Sku, colas[0].Name, colas[0].Barcode, colas[0].SalePrice, colas[0].UnitAbbreviation));

        Assert.Equal([cola], (await search.SearchAsync("4006381")).Select(p => p.ProductId));
        Assert.Equal([zero], (await search.SearchAsync("COLA-2")).Select(p => p.ProductId));
        Assert.Equal([choco], (await search.SearchAsync("chocolte")).Select(p => p.ProductId));   // one letter missing
        Assert.Equal([juice], (await search.SearchAsync("عصيرة")).Select(p => p.ProductId));        // ta marbuta typed for ra
        Assert.Single(await search.SearchAsync("o", limit: 1));
        Assert.Empty(await search.SearchAsync("  "));
    }
}
