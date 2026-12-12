using Catalog.Domain.Entities;
using Catalog.Domain.ValueObjects;

namespace Catalog.Tests.Domain;

/// <summary>MISS-13a: the product's cost price kept as the average cost of the stock.</summary>
public sealed class ProductAverageCostTests
{
    private static Product NewProduct(decimal? cost) =>
        Product.Create("AVG-1", "Average", CategoryId.New(), UnitId.New(), 20m, cost).Value;

    [Fact(DisplayName = "Average cost: on-hand stock and the delivery are weighted by quantity")]
    public void WeightedAverage()
    {
        var product = NewProduct(10m);

        Assert.True(product.ApplyReceivedCost(quantityOnHandBefore: 10m, receivedQuantity: 30m, unitCost: 14m).IsSuccess);

        Assert.Equal(13m, product.CostPrice);   // (10x10 + 30x14) / 40
    }

    [Fact(DisplayName = "Average cost: a product with no cost yet takes the delivery's cost")]
    public void NoCostYet_TakesReceivedCost()
    {
        var product = NewProduct(null);

        product.ApplyReceivedCost(5m, 2m, 7.5m);

        Assert.Equal(7.5m, product.CostPrice);
    }

    [Theory(DisplayName = "Average cost: nothing (or less than nothing) on hand - the delivery's cost becomes the cost")]
    [InlineData(0)]
    [InlineData(-3)]
    public void NothingOnHand_TakesReceivedCost(int onHand)
    {
        var product = NewProduct(10m);

        product.ApplyReceivedCost(onHand, 4m, 12m);

        Assert.Equal(12m, product.CostPrice);
    }

    [Fact(DisplayName = "Average cost: kept to 4 decimals")]
    public void RoundedToFourDecimals()
    {
        var product = NewProduct(1m);

        product.ApplyReceivedCost(2m, 1m, 2m);   // 4 / 3

        Assert.Equal(1.3333m, product.CostPrice);
    }

    [Fact(DisplayName = "Average cost: a quantity of zero or a negative cost is refused and changes nothing")]
    public void Refusals()
    {
        var product = NewProduct(10m);

        Assert.Equal("Catalog.Product.ReceivedQuantityInvalid", product.ApplyReceivedCost(1m, 0m, 5m).Error.Code);
        Assert.Equal("Catalog.Product.NegativeCostPrice", product.ApplyReceivedCost(1m, 1m, -1m).Error.Code);
        Assert.Equal(10m, product.CostPrice);
    }
}
