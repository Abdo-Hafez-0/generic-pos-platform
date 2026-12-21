using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using Catalog.Contracts.Interfaces;
using Catalog.Contracts.Models;
using Purchasing.Application.Commands;
using Purchasing.UI.Resources;

namespace Purchasing.UI.ViewModels;

/// <summary>MISS-15b: a product of the delivery just received and how many labels it gets (the quantity that arrived to start).</summary>
public sealed class ReceivedLabelRow(Guid productId, string name, string sku, int copies) : System.ComponentModel.INotifyPropertyChanged
{
    private string _copiesText = copies.ToString(CultureInfo.CurrentCulture);

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public Guid ProductId { get; } = productId;
    public string Name { get; } = name;
    public string Sku { get; } = sku;

    public string CopiesText
    {
        get => _copiesText;
        set
        {
            if (_copiesText == value) return;
            _copiesText = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(CopiesText)));
        }
    }
}

/// <summary>
/// MISS-15b (owner, 2026-12-21): right after a delivery is received, an offer to print its labels - each product that arrived, with the
/// quantity that arrived as the number of labels (a whole number; a weighed quantity gets 1; at most 100), changed before printing if need
/// be. Printed by the till (IProductLabels); offered only when a label printer is set up and the person may print labels.
/// </summary>
public sealed partial class PurchaseOrdersViewModel
{
    private bool _canPrintLabels;
    private ICommand? _printReceivedLabelsCommand, _dismissLabelsCommand;

    public ObservableCollection<ReceivedLabelRow> ReceivedLabels { get; } = [];

    /// <summary>The offer is shown (a delivery was just received and labels can be printed here).</summary>
    public bool HasLabelOffer => ReceivedLabels.Count > 0;

    public ICommand PrintReceivedLabelsCommand => _printReceivedLabelsCommand ??= Command(PrintReceivedLabelsAsync, () => HasLabelOffer);

    public ICommand DismissLabelsCommand => _dismissLabelsCommand ??= Command(() => { ClearLabelOffer(); return Task.CompletedTask; }, () => HasLabelOffer);

    private async Task RefreshCanPrintLabelsAsync(CancellationToken cancellationToken)
    {
        var can = await _runner.QueryAsync(async (scope, ct) => scope.Find<IProductLabels>() is { } labels && await labels.CanPrintAsync(ct), cancellationToken);
        _canPrintLabels = can.IsSuccess && can.Value;
    }

    /// <summary>After a delivery: the products that arrived (from the order's lines) become the offer.</summary>
    private void OfferLabels(IReadOnlyList<ReceiveLineQuantity>? delivery, IReadOnlyList<OrderLineRow> linesBefore)
    {
        ClearLabelOffer();
        if (!_canPrintLabels) return;
        var arrived = new List<(OrderLineRow Line, decimal Quantity)>();
        if (delivery is null)
            arrived.AddRange(linesBefore.Where(l => l.OutstandingQuantity > 0m).Select(l => (l, l.OutstandingQuantity)));   // everything still expected
        else
            foreach (var d in delivery.Where(d => d.Quantity > 0m))
                if (linesBefore.FirstOrDefault(l => l.LineId == d.LineId) is { } line) arrived.Add((line, d.Quantity));
        foreach (var group in arrived.GroupBy(a => a.Line.Line.ProductId))
        {
            var first = group.First().Line;
            var quantity = group.Sum(a => a.Quantity);
            var copies = decimal.Truncate(quantity) == quantity ? (int)Math.Clamp(quantity, 1m, 100m) : 1;
            ReceivedLabels.Add(new ReceivedLabelRow(group.Key, first.ProductName, first.ProductSku, copies));
        }

        Raise(nameof(HasLabelOffer));
    }

    private void ClearLabelOffer()
    {
        if (ReceivedLabels.Count == 0) return;
        ReceivedLabels.Clear();
        Raise(nameof(HasLabelOffer));
    }

    private async Task PrintReceivedLabelsAsync()
    {
        var requests = new List<ProductLabelRequest>(ReceivedLabels.Count);
        foreach (var row in ReceivedLabels)
        {
            if (!int.TryParse(row.CopiesText, NumberStyles.Integer, CultureInfo.CurrentCulture, out var copies) || copies is < 0 or > 100)
            {
                ErrorMessage = string.Format(CultureInfo.CurrentCulture, PurchasingText.LabelCopiesInvalid, row.Name);
                StatusMessage = null;
                return;
            }

            if (copies > 0) requests.Add(new ProductLabelRequest(row.ProductId, copies));   // 0: no label for that one
        }

        var printed = await _runner.QueryAsync((scope, ct) => scope.Get<IProductLabels>().PrintAsync(requests, ct));
        if (!Accept(printed)) return;
        if (!printed.Value.IsSuccess)
        {
            ErrorMessage = printed.Value.ErrorMessage;
            StatusMessage = null;
            return;
        }

        ClearLabelOffer();
        StatusMessage = string.Format(CultureInfo.CurrentCulture, PurchasingText.LabelsPrinted, printed.Value.Labels, printed.Value.Products);
    }
}
