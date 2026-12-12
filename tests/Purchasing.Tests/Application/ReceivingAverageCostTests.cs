using Catalog.Contracts.Interfaces;
using Catalog.Contracts.Models;
using Inventory.Contracts.Interfaces;
using Inventory.Contracts.Models;
using Microsoft.Extensions.DependencyInjection;
using Platform.Application.Abstractions.Data;
using Platform.Core.Results;
using Purchasing.Application.Commands;
using Purchasing.Infrastructure.DependencyInjection;
using Purchasing.Infrastructure.Persistence;
using Suppliers.Contracts.Interfaces;
using Tests.Common;

namespace Purchasing.Tests.Application;

/// <summary>MISS-13a: receiving a purchase order updates each product's average cost from the stock on hand BEFORE the delivery.</summary>
public sealed class ReceivingAverageCostTests
{
    /// <summary>Stock that grows when a receipt is recorded - so the test sees whether on-hand was read before or after it.</summary>
    private sealed class LiveStock : IStockReceiptService, IInventoryReader
    {
        public Dictionary<Guid, decimal> OnHand { get; } = [];

        public Task<ReceiveStockResult> ReceiveStockAsync(Guid catalogProductId, Guid warehouseId, decimal quantity, string? reference = null,
            CancellationToken cancellationToken = default)
        {
            OnHand[catalogProductId] = OnHand.GetValueOrDefault(catalogProductId) + quantity;
            return Task.FromResult(ReceiveStockResult.Success(Guid.NewGuid()));
        }

        public Task<decimal> GetTotalOnHandAsync(Guid catalogProductId, CancellationToken cancellationToken = default)
            => Task.FromResult(OnHand.GetValueOrDefault(catalogProductId));

        public Task<StockLevelDto?> GetStockLevelAsync(Guid stockItemId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<StockLevelDto?> GetStockLevelByProductAsync(Guid catalogProductId, Guid warehouseId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<StockLevelDto>> GetAllStockLevelsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<WarehouseDto>> GetAllWarehousesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class RecordingCosts : IProductCostService
    {
        public List<(Guid ProductId, decimal OnHandBefore, decimal Received, decimal UnitCost)> Calls { get; } = [];
        public bool Fail { get; set; }

        public Task<ProductCostUpdateResult> ApplyReceivedCostAsync(Guid productId, decimal quantityOnHandBefore, decimal receivedQuantity, decimal unitCost,
            CancellationToken cancellationToken = default)
        {
            Calls.Add((productId, quantityOnHandBefore, receivedQuantity, unitCost));
            return Task.FromResult(Fail
                ? ProductCostUpdateResult.Failure("Catalog.Stub", "catalog offline")
                : ProductCostUpdateResult.Success(null, unitCost));
        }
    }

    /// <summary>Runs the work as the desktop would inside its transaction (no real rollback here: only the handler's path is under test).</summary>
    private sealed class PassThroughAtomic : IAtomicOperation
    {
        public bool IsActive { get; private set; }

        public async Task<Result<T>> ExecuteAsync<T>(Func<Task<Result<T>>> work, CancellationToken cancellationToken = default)
        {
            IsActive = true;
            try { return await work(); }
            finally { IsActive = false; }
        }
    }

    private sealed record Env(TestModuleDatabase<PurchasingDbContext> Db, StubSuppliers Suppliers, StubCatalog Catalog, LiveStock Stock, RecordingCosts Costs);

    private static async Task<Env> NewEnv(bool withCosts = true, bool atomic = false)
    {
        var suppliers = new StubSuppliers();
        var catalog = new StubCatalog();
        var stock = new LiveStock();
        var costs = new RecordingCosts();
        var db = await TestModuleDatabase<PurchasingDbContext>.CreateAsync(s =>
        {
            s.AddPurchasingCore();
            s.AddSingleton<ISupplierLookup>(suppliers);
            s.AddSingleton<IProductLookup>(catalog);
            s.AddSingleton<IStockReceiptService>(stock);
            s.AddSingleton<IInventoryReader>(stock);
            s.AddSingleton<IStockIssueService>(new StubIssues());
            if (withCosts) s.AddSingleton<IProductCostService>(costs);
            if (atomic) s.AddScoped<IAtomicOperation, PassThroughAtomic>();
        });
        return new Env(db, suppliers, catalog, stock, costs);
    }

    private static async Task<Guid> PlacedOrder(Env e, params (string Sku, decimal Qty, decimal Cost)[] lines)
    {
        var order = await e.Db.InScopeAsync(async sp => (await sp.GetRequiredService<CreatePurchaseOrderCommandHandler>()
            .HandleAsync(new CreatePurchaseOrderCommand(e.Suppliers.Register(), "REF"))).Value);
        foreach (var (sku, qty, cost) in lines)
        {
            var added = await e.Db.InScopeAsync(sp => sp.GetRequiredService<AddPurchaseOrderLineCommandHandler>()
                .HandleAsync(new AddPurchaseOrderLineCommand(order, sku, qty, cost)));
            Assert.True(added.IsSuccess, added.IsFailure ? added.Error.ToString() : null);
        }
        Assert.True((await e.Db.InScopeAsync(sp => sp.GetRequiredService<SubmitPurchaseOrderCommandHandler>()
            .HandleAsync(new SubmitPurchaseOrderCommand(order)))).IsSuccess);
        return order;
    }

    private static readonly Guid Warehouse = Guid.NewGuid();

    private static Task<Result<int>> Receive(Env e, Guid order, params ReceiveLineQuantity[] lines)
        => e.Db.InScopeAsync(sp => sp.GetRequiredService<ReceivePurchaseOrderCommandHandler>()
            .HandleAsync(new ReceivePurchaseOrderCommand(order, Warehouse, lines.Length > 0 ? lines : null)));

    [Fact(DisplayName = "Receiving (MISS-13a): each line blends its unit cost into the product's cost with the stock on hand BEFORE it arrived")]
    public async Task EachLine_UpdatesCost_WithOnHandBefore()
    {
        var e = await NewEnv();
        await using var _ = e.Db;
        var a = e.Catalog.Register("A");
        var b = e.Catalog.Register("B");
        e.Stock.OnHand[a] = 5m;
        var order = await PlacedOrder(e, ("A", 3m, 12m), ("B", 7m, 2.5m));

        var r = await Receive(e, order);

        Assert.True(r.IsSuccess, r.IsFailure ? r.Error.ToString() : null);
        Assert.Contains((a, 5m, 3m, 12m), e.Costs.Calls);
        Assert.Contains((b, 0m, 7m, 2.5m), e.Costs.Calls);
        Assert.Equal(8m, e.Stock.OnHand[a]);
    }

    [Fact(DisplayName = "Receiving (MISS-13a): a part delivery blends only what arrived")]
    public async Task PartDelivery_BlendsWhatArrived()
    {
        var e = await NewEnv();
        await using var _ = e.Db;
        var a = e.Catalog.Register("A");
        var order = await PlacedOrder(e, ("A", 10m, 4m));
        var lineId = (await e.Db.InScopeAsync(sp => sp.GetRequiredService<Purchasing.Application.Queries.GetPurchaseOrderQueryHandler>()
            .HandleAsync(new Purchasing.Application.Queries.GetPurchaseOrderQuery(order))))!.Lines.Single().LineId;

        await Receive(e, order, new ReceiveLineQuantity(lineId, 4m));
        await Receive(e, order, new ReceiveLineQuantity(lineId, 6m));

        Assert.Equal([(a, 0m, 4m, 4m), (a, 4m, 6m, 4m)], e.Costs.Calls);
    }

    [Fact(DisplayName = "Receiving (MISS-13a): in the desktop's transaction a cost that cannot be updated refuses the whole delivery")]
    public async Task CostFailure_InTransaction_RefusesDelivery()
    {
        var e = await NewEnv(atomic: true);
        await using var _ = e.Db;
        e.Catalog.Register("A");
        e.Costs.Fail = true;
        var order = await PlacedOrder(e, ("A", 2m, 3m));

        var r = await Receive(e, order);

        Assert.True(r.IsFailure);
        Assert.Equal("Purchasing.Receive.CostUpdateFailed", r.Error.Code);
    }

    [Fact(DisplayName = "Receiving (MISS-13a): without Catalog's cost service (no Catalog module) receiving works as before")]
    public async Task NoCostService_ReceivesAsBefore()
    {
        var e = await NewEnv(withCosts: false);
        await using var _ = e.Db;
        e.Catalog.Register("A");
        var order = await PlacedOrder(e, ("A", 2m, 3m));

        Assert.True((await Receive(e, order)).IsSuccess);
        Assert.Empty(e.Costs.Calls);
    }
}
