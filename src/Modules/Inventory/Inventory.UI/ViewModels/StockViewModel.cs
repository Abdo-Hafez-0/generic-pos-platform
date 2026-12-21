using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using Inventory.Application.Commands;
using Inventory.Application.Queries;
using Inventory.Contracts.Models;
using Inventory.Domain.Enums;
using Inventory.UI.Resources;
using Platform.Core.Results;
using Platform.Presentation.Actions;
using Platform.Presentation.Mvvm;
using Platform.Presentation.Screens;

namespace Inventory.UI.ViewModels;

/// <summary>A warehouse filter choice; <see cref="WarehouseId"/> null means every warehouse.</summary>
public sealed record WarehouseChoice(Guid? WarehouseId, string Name);

/// <summary>An adjustment reason with its plain-words name.</summary>
public sealed record ReasonChoice(AdjustmentReason Reason, string Name);

/// <summary>MISS-14c: a product running low as the Stock screen lists it - what is left and its level ("5 (shop-wide)" or its own).</summary>
public sealed record RunningLowRow(RunningLowItem Item)
{
    public string LeftText => Item.OnHand.ToString("0.###", CultureInfo.CurrentCulture);
    public string LevelText => Item.OwnLevel
        ? Item.Level.ToString("0.###", CultureInfo.CurrentCulture)
        : string.Format(CultureInfo.CurrentCulture, InventoryText.ShopWideLevel, Item.Level.ToString("0.###", CultureInfo.CurrentCulture));
    public bool IsOut => Item.OnHand <= 0m;
}

/// <summary>
/// The stock screen (FIX-01c): what is on hand per product and warehouse (filter by warehouse and SKU/name), receive stock by SKU or
/// barcode, and correct the selected line with a reason. Through the runner and the Inventory handlers, which authorize
/// (inventory.stock.receive, inventory.stock.adjust) and keep the movement history.
/// </summary>
public sealed class StockViewModel : ViewModelBase, INavigationAware
{
    private readonly IUiActionRunner _runner;

    private string _searchText = string.Empty;
    private WarehouseChoice? _filterWarehouse;
    private StockOverviewItem? _selected;
    private bool _hasNoWarehouses;
    private string? _resultInfo;

    private string _receiveCode = string.Empty;
    private WarehouseDto? _receiveWarehouse;
    private string _receiveQuantity = string.Empty;
    private string _receiveReference = string.Empty;

    private string _adjustBy = string.Empty;
    private ReasonChoice? _adjustReason;
    private string _adjustNotes = string.Empty;
    private bool _isReceiving;
    private bool _isCorrecting;
    private bool _showRunningLow;
    private string _shopWideText = string.Empty;

    public StockViewModel(IUiActionRunner runner)
    {
        _runner = runner;
        Reasons =
        [
            new(AdjustmentReason.CycleCount, InventoryText.ReasonCycleCount),
            new(AdjustmentReason.DamageWrite, InventoryText.ReasonDamageWrite),
            new(AdjustmentReason.Found, InventoryText.ReasonFound),
            new(AdjustmentReason.TransferIn, InventoryText.ReasonTransferIn),
            new(AdjustmentReason.TransferOut, InventoryText.ReasonTransferOut),
            new(AdjustmentReason.OpeningBalance, InventoryText.ReasonOpeningBalance),
            new(AdjustmentReason.Other, InventoryText.ReasonOther),
        ];
        _adjustReason = Reasons[0];

        SearchCommand = Command(() => RefreshAsync(CancellationToken.None));
        SaveShopWideCommand = Command(SaveShopWideAsync, () => !string.IsNullOrWhiteSpace(ShopWideText));   // MISS-14c
        ReceiveCommand = Command(ReceiveAsync, () => IsReceiving && !string.IsNullOrWhiteSpace(ReceiveCode) && !string.IsNullOrWhiteSpace(ReceiveQuantity));
        AdjustCommand = Command(AdjustAsync, () => IsCorrecting && Selected is not null && !string.IsNullOrWhiteSpace(AdjustBy) && AdjustReason is not null);
        // MISS-08c (owner's choices): "Receive stock" by the title and the row's "Correct" open the panel beside the list
        NewReceiptCommand = Command(() => { CloseEditor(); IsReceiving = true; return Task.CompletedTask; }, () => !IsEditorOpen);
        CorrectRowCommand = Command<StockOverviewItem>(row => { Selected = row; CloseEditor(); IsCorrecting = true; return Task.CompletedTask; }, row => !IsEditorOpen && row is not null);
        CancelCommand = Command(() => { CloseEditor(); return Task.CompletedTask; }, () => IsEditorOpen);
    }

    public ObservableCollection<StockOverviewItem> Stock { get; } = [];

    /// <summary>MISS-14c: the products at or under their level, least left first.</summary>
    public ObservableCollection<RunningLowRow> RunningLow { get; } = [];

    public ICommand SaveShopWideCommand { get; }

    /// <summary>MISS-14c: the "Running low" list is shown in place of all the stock.</summary>
    public bool ShowRunningLow
    {
        get => _showRunningLow;
        set { if (Set(ref _showRunningLow, value)) { Raise(nameof(ShowAllStock)); Raise(nameof(RunningLowTabText)); } }
    }

    public bool ShowAllStock { get => !ShowRunningLow; set => ShowRunningLow = !value; }

    /// <summary>"Running low (3)".</summary>
    public string RunningLowTabText => string.Format(CultureInfo.CurrentCulture, InventoryText.RunningLowTab, RunningLow.Count);

    /// <summary>The shop-wide number: a product without its own reorder level is running low at this many or fewer.</summary>
    public string ShopWideText { get => _shopWideText; set => Set(ref _shopWideText, value); }
    public ObservableCollection<WarehouseChoice> FilterWarehouses { get; } = [];
    public ObservableCollection<WarehouseDto> Warehouses { get; } = [];
    public IReadOnlyList<ReasonChoice> Reasons { get; }

    public ICommand SearchCommand { get; }
    public ICommand ReceiveCommand { get; }
    public ICommand AdjustCommand { get; }
    public ICommand NewReceiptCommand { get; }
    public ICommand CorrectRowCommand { get; }
    public ICommand CancelCommand { get; }

    /// <summary>The panel shows a stock receipt.</summary>
    public bool IsReceiving { get => _isReceiving; private set { if (Set(ref _isReceiving, value)) Raise(nameof(IsEditorOpen)); } }

    /// <summary>The panel shows a correction of the selected line.</summary>
    public bool IsCorrecting { get => _isCorrecting; private set { if (Set(ref _isCorrecting, value)) Raise(nameof(IsEditorOpen)); } }

    /// <summary>The panel beside the list is open.</summary>
    public bool IsEditorOpen => IsReceiving || IsCorrecting;

    public string SearchText { get => _searchText; set => Set(ref _searchText, value); }
    public WarehouseChoice? FilterWarehouse { get => _filterWarehouse; set => Set(ref _filterWarehouse, value); }
    public StockOverviewItem? Selected { get => _selected; set => Set(ref _selected, value); }
    public bool HasNoWarehouses { get => _hasNoWarehouses; private set => Set(ref _hasNoWarehouses, value); }
    public string? ResultInfo { get => _resultInfo; private set => Set(ref _resultInfo, value); }

    public string ReceiveCode { get => _receiveCode; set => Set(ref _receiveCode, value); }
    public WarehouseDto? ReceiveWarehouse { get => _receiveWarehouse; set => Set(ref _receiveWarehouse, value); }
    public string ReceiveQuantity { get => _receiveQuantity; set => Set(ref _receiveQuantity, value); }
    public string ReceiveReference { get => _receiveReference; set => Set(ref _receiveReference, value); }

    public string AdjustBy { get => _adjustBy; set => Set(ref _adjustBy, value); }
    public ReasonChoice? AdjustReason { get => _adjustReason; set => Set(ref _adjustReason, value); }
    public string AdjustNotes { get => _adjustNotes; set => Set(ref _adjustNotes, value); }

    public Task OnNavigatedToAsync(CancellationToken cancellationToken = default) => BusyAsync(async () =>
    {
        var warehouses = await _runner.RunAsync((scope, ct) => scope.Get<GetWarehousesQueryHandler>().HandleAsync(new GetWarehousesQuery(ActiveOnly: true), ct), cancellationToken);
        if (!Accept(warehouses)) return;

        var filterId = FilterWarehouse?.WarehouseId;
        var receiveId = ReceiveWarehouse?.WarehouseId;
        Warehouses.Clear();
        FilterWarehouses.Clear();
        FilterWarehouses.Add(new WarehouseChoice(null, InventoryText.AllWarehouses));
        foreach (var warehouse in warehouses.Value.OrderBy(w => w.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            Warehouses.Add(warehouse);
            FilterWarehouses.Add(new WarehouseChoice(warehouse.WarehouseId, warehouse.Name));
        }

        HasNoWarehouses = Warehouses.Count == 0;
        FilterWarehouse = FilterWarehouses.FirstOrDefault(w => w.WarehouseId == filterId) ?? FilterWarehouses[0];
        ReceiveWarehouse = Warehouses.FirstOrDefault(w => w.WarehouseId == receiveId) ?? (Warehouses.Count == 1 ? Warehouses[0] : null);

        await RefreshAsync(cancellationToken);
    });

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var (search, warehouseId) = (SearchText, FilterWarehouse?.WarehouseId);
        var stock = await _runner.RunAsync((scope, ct) => scope.Get<GetStockOverviewQueryHandler>().HandleAsync(new GetStockOverviewQuery(search, warehouseId), ct), cancellationToken);
        if (Accept(stock)) Show(stock.Value);
        await RefreshRunningLowAsync(cancellationToken);
    }

    /// <summary>MISS-14c: the running-low list of the warehouse chosen (or all) and the shop-wide number.</summary>
    private async Task RefreshRunningLowAsync(CancellationToken cancellationToken)
    {
        var warehouseId = FilterWarehouse?.WarehouseId;
        var low = await _runner.RunAsync((scope, ct) => scope.Get<GetRunningLowQueryHandler>().HandleAsync(new GetRunningLowQuery(warehouseId), ct), cancellationToken);
        if (!Accept(low)) return;
        RunningLow.Clear();
        foreach (var item in low.Value.Items) RunningLow.Add(new RunningLowRow(item));
        ShopWideText = low.Value.ShopWideLevel.ToString("0.###", CultureInfo.CurrentCulture);
        Raise(nameof(RunningLowTabText));
    }

    private async Task SaveShopWideAsync()
    {
        if (!decimal.TryParse(ShopWideText, NumberStyles.Number, CultureInfo.CurrentCulture, out var level) || level < 0m)
        {
            ErrorMessage = InventoryText.ShopWideInvalid;
            StatusMessage = null;
            return;
        }

        var saved = await _runner.RunAsync((scope, ct) => scope.Get<SetRunningLowDefaultCommandHandler>().HandleAsync(new SetRunningLowDefaultCommand(level), ct));
        if (!Accept(saved)) return;
        await RefreshRunningLowAsync(CancellationToken.None);
        StatusMessage = string.Format(CultureInfo.CurrentCulture, InventoryText.ShopWideSaved, ShopWideText);
    }

    private async Task ReceiveAsync()
    {
        if (ReceiveWarehouse is not { } warehouse) { Fail(HasNoWarehouses ? InventoryText.NoWarehouses : InventoryText.ChooseWarehouse); return; }
        if (!decimal.TryParse(ReceiveQuantity, NumberStyles.Number, CultureInfo.CurrentCulture, out var quantity) || quantity <= 0) { Fail(InventoryText.QuantityInvalid); return; }

        var (code, reference) = (ReceiveCode, string.IsNullOrWhiteSpace(ReceiveReference) ? null : ReceiveReference.Trim());
        var (search, filterId) = (SearchText, FilterWarehouse?.WarehouseId);
        var received = await _runner.RunAsync<(StockProduct Product, IReadOnlyList<StockOverviewItem> Stock)>(async (scope, ct) =>
        {
            var product = await scope.Get<FindStockProductQueryHandler>().HandleAsync(new FindStockProductQuery(code), ct);
            if (product.IsFailure) return Result.Failure<(StockProduct, IReadOnlyList<StockOverviewItem>)>(product.Error);

            var added = await scope.Get<AddStockCommandHandler>().HandleAsync(new AddStockCommand(product.Value.ProductId, warehouse.WarehouseId, quantity, null, reference), ct);
            if (added.IsFailure) return Result.Failure<(StockProduct, IReadOnlyList<StockOverviewItem>)>(added.Error);

            var stock = await scope.Get<GetStockOverviewQueryHandler>().HandleAsync(new GetStockOverviewQuery(search, filterId), ct);
            return stock.IsFailure
                ? Result.Failure<(StockProduct, IReadOnlyList<StockOverviewItem>)>(stock.Error)
                : Result.Success((product.Value, stock.Value));
        });

        if (!Accept(received)) return;
        Show(received.Value.Stock);
        CloseEditor();
        StatusMessage = string.Format(CultureInfo.CurrentCulture, InventoryText.Received, quantity, received.Value.Product.Name, warehouse.Name);
    }

    private void CloseEditor()
    {
        ReceiveCode = ReceiveQuantity = ReceiveReference = string.Empty;
        AdjustBy = AdjustNotes = string.Empty;
        IsReceiving = IsCorrecting = false;
    }

    private async Task AdjustAsync()
    {
        if (Selected is not { } line || AdjustReason is not { } reason) return;
        if (!decimal.TryParse(AdjustBy, NumberStyles.Number, CultureInfo.CurrentCulture, out var change) || change == 0) { Fail(InventoryText.AdjustInvalid); return; }

        var notes = string.IsNullOrWhiteSpace(AdjustNotes) ? null : AdjustNotes.Trim();
        var (search, filterId) = (SearchText, FilterWarehouse?.WarehouseId);
        var adjusted = await _runner.RunAsync<IReadOnlyList<StockOverviewItem>>(async (scope, ct) =>
        {
            var done = await scope.Get<AdjustStockCommandHandler>().HandleAsync(new AdjustStockCommand(line.StockItemId, change, reason.Reason, notes), ct);
            if (done.IsFailure) return Result.Failure<IReadOnlyList<StockOverviewItem>>(done.Error);
            return await scope.Get<GetStockOverviewQueryHandler>().HandleAsync(new GetStockOverviewQuery(search, filterId), ct);
        });

        if (!Accept(adjusted)) return;
        Show(adjusted.Value);
        CloseEditor();
        StatusMessage = string.Format(CultureInfo.CurrentCulture, InventoryText.Adjusted, line.ProductName, line.WarehouseName, "‎" + change.ToString("+0.###;-0.###", CultureInfo.CurrentCulture));   // the sign stays in front in Arabic
    }

    private void Show(IReadOnlyList<StockOverviewItem> stock)
    {
        var selectedId = Selected?.StockItemId;
        Stock.Clear();
        foreach (var item in stock) Stock.Add(item);
        Selected = Stock.FirstOrDefault(s => s.StockItemId == selectedId);
        ResultInfo = Stock.Count == 0 ? InventoryText.NoStock : null;
    }

    private void Fail(string message)
    {
        ErrorMessage = message;
        StatusMessage = null;
    }
}
