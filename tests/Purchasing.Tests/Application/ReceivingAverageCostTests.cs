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

    /// <summary>MISS-13c: the accounting module's supplier ledger, as a stub that records what Purchasing reports (and can refuse).</summary>
    private sealed class RecordingLedger : Accounting.Contracts.Interfaces.ISupplierLedger
    {
        public List<(string Kind, Accounting.Contracts.Models.SupplierGoodsRequest Request)> Calls { get; } = [];
        public bool Fail { get; set; }

        public Task<Accounting.Contracts.Models.SupplierLedgerOutcome> RecordGoodsReceivedAsync(Accounting.Contracts.Models.SupplierGoodsRequest request, CancellationToken cancellationToken = default)
            => Record("received", request);

        public Task<Accounting.Contracts.Models.SupplierLedgerOutcome> RecordGoodsReturnedAsync(Accounting.Contracts.Models.SupplierGoodsRequest request, CancellationToken cancellationToken = default)
            => Record("returned", request);

        private Task<Accounting.Contracts.Models.SupplierLedgerOutcome> Record(string kind, Accounting.Contracts.Models.SupplierGoodsRequest request)
        {
            if (Fail) return Task.FromResult(Accounting.Contracts.Models.SupplierLedgerOutcome.Failure("Accounting.Stub", "accounts offline"));
            Calls.Add((kind, request));
            return Task.FromResult(Accounting.Contracts.Models.SupplierLedgerOutcome.Success(0m));
        }
    }

    private sealed record Env(TestModuleDatabase<PurchasingDbContext> Db, StubSuppliers Suppliers, StubCatalog Catalog, LiveStock Stock, RecordingCosts Costs, RecordingLedger Ledger);

    private static async Task<Env> NewEnv(bool withCosts = true, bool atomic = false, bool withLedger = false)
    {
        var suppliers = new StubSuppliers();
        var catalog = new StubCatalog();
        var stock = new LiveStock();
        var costs = new RecordingCosts();
        var ledger = new RecordingLedger();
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
            if (withLedger) s.AddSingleton<Accounting.Contracts.Interfaces.ISupplierLedger>(ledger);
        });
        return new Env(db, suppliers, catalog, stock, costs, ledger);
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

    [Fact(DisplayName = "Receiving (MISS-13c): each delivery goes on the supplier's account once, worth its quantities at the order's unit costs")]
    public async Task Delivery_GoesOnTheSuppliersAccount()
    {
        var e = await NewEnv(withLedger: true);
        await using var _ = e.Db;
        e.Catalog.Register("A");
        e.Catalog.Register("B");
        var order = await PlacedOrder(e, ("A", 4m, 2.5m), ("B", 10m, 1.25m));
        var lines = await e.Db.InScopeAsync(sp => sp.GetRequiredService<Purchasing.Contracts.Interfaces.IPurchaseOrderReader>().GetAsync(order));

        Assert.True((await Receive(e, order, new ReceiveLineQuantity(lines!.Lines[0].LineId, 2m))).IsSuccess);
        Assert.True((await Receive(e, order)).IsSuccess);

        Assert.Equal(2, e.Ledger.Calls.Count);
        Assert.All(e.Ledger.Calls, c => Assert.Equal(("received", lines.SupplierId, "delivery", lines.Number), (c.Kind, c.Request.SupplierId, c.Request.ReferenceType, c.Request.Document)));
        Assert.Equal([5m, 17.5m], e.Ledger.Calls.Select(c => c.Request.Amount));   // 2 x 2.50, then 2 x 2.50 + 10 x 1.25
        Assert.NotEqual(e.Ledger.Calls[0].Request.ReferenceId, e.Ledger.Calls[1].Request.ReferenceId);
    }

    [Fact(DisplayName = "Receiving (MISS-13c): in the desktop's transaction a supplier account that refuses the delivery refuses the whole delivery")]
    public async Task LedgerFailure_InTransaction_RefusesDelivery()
    {
        var e = await NewEnv(atomic: true, withLedger: true);
        await using var _ = e.Db;
        e.Catalog.Register("A");
        e.Ledger.Fail = true;
        var order = await PlacedOrder(e, ("A", 2m, 3m));

        var r = await Receive(e, order);

        Assert.Equal("Purchasing.Receive.SupplierAccountFailed", r.Error.Code);
    }

    [Fact(DisplayName = "Returns (MISS-13c): goods sent back come off the supplier's account at the order's unit cost")]
    public async Task Return_ComesOffTheSuppliersAccount()
    {
        var e = await NewEnv(withLedger: true);
        await using var _ = e.Db;
        e.Catalog.Register("A");
        var order = await PlacedOrder(e, ("A", 4m, 2.5m));
        Assert.True((await Receive(e, order)).IsSuccess);
        var line = (await e.Db.InScopeAsync(sp => sp.GetRequiredService<Purchasing.Contracts.Interfaces.IPurchaseOrderReader>().GetAsync(order)))!.Lines[0].LineId;

        var returned = await e.Db.InScopeAsync(sp => sp.GetRequiredService<ReturnToSupplierCommandHandler>()
            .HandleAsync(new ReturnToSupplierCommand(order, "Damaged", [new ReturnLineQuantity(line, 1m)])));

        Assert.True(returned.IsSuccess, returned.IsFailure ? returned.Error.ToString() : null);
        var call = e.Ledger.Calls[^1];
        Assert.Equal(("returned", "supplier-return", returned.Value, 2.5m), (call.Kind, call.Request.ReferenceType, call.Request.ReferenceId, call.Request.Amount));
        Assert.StartsWith("RT-", call.Request.Document);
    }
}
