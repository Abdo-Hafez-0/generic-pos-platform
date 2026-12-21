using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using Catalog.Contracts.Interfaces;
using Catalog.Contracts.Models;
using Catalog.UI.Resources;
using Platform.Core.Results;

namespace Catalog.UI.ViewModels;

/// <summary>MISS-15a: a product in the labels panel and how many labels it gets.</summary>
public sealed class LabelLine(ProductRow row) : System.ComponentModel.INotifyPropertyChanged
{
    private string _copiesText = "1";

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public ProductRow Row { get; } = row;
    public string Name => Row.Product.Name;
    public string Sku => Row.Product.Sku;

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
/// MISS-15a (owner, 2026-12-21): "Print labels..." on the Products screen - the products ticked in the list (or one row's "⋯ &gt; Print
/// labels...") go into a panel beside the list with how many labels each (1 to start); Print sends them to this computer's label printer
/// through the till (IProductLabels: the till's price, the first barcode or the SKU). Offered only when a label printer is set up and the
/// signed-in person may print labels.
/// </summary>
public sealed partial class ProductsViewModel
{
    private bool _canPrintLabels;
    private bool _isLabelsOpen;
    private ICommand? _labelRowCommand, _printLabelsCommand, _closeLabelsCommand, _removeLabelCommand;

    public ObservableCollection<LabelLine> LabelLines { get; } = [];

    /// <summary>A label printer is set up here and the signed-in person may print labels.</summary>
    public bool CanPrintLabels { get => _canPrintLabels; private set => Set(ref _canPrintLabels, value); }

    public bool IsLabelsOpen
    {
        get => _isLabelsOpen;
        private set { if (Set(ref _isLabelsOpen, value)) { Raise(nameof(IsListMode)); Raise(nameof(IsSidePanelOpen)); } }
    }

    /// <summary>The editor or the labels panel is beside the list.</summary>
    public bool IsSidePanelOpen => IsEditorOpen || IsLabelsOpen;

    /// <summary>"⋯ &gt; Print labels..." on a row: that product joins the labels panel.</summary>
    public ICommand LabelRowCommand => _labelRowCommand ??= Command<ProductRow>(row => { AddLabels(row is null ? [] : [row]); return Task.CompletedTask; },
        row => row is not null && CanPrintLabels && !IsEditorOpen);

    public ICommand PrintLabelsCommand => _printLabelsCommand ??= Command(PrintLabelsAsync, () => IsLabelsOpen && LabelLines.Count > 0);

    public ICommand CloseLabelsCommand => _closeLabelsCommand ??= Command(() => { CloseLabels(); return Task.CompletedTask; }, () => IsLabelsOpen);

    public ICommand RemoveLabelCommand => _removeLabelCommand ??= Command<LabelLine>(line =>
    {
        if (line is not null) LabelLines.Remove(line);
        if (LabelLines.Count == 0) CloseLabels();
        return Task.CompletedTask;
    }, line => line is not null);

    /// <summary>The products chosen (the rows ticked in the list) join the labels panel, each once; the panel opens.</summary>
    public void AddLabels(IEnumerable<ProductRow> rows)
    {
        if (!CanPrintLabels || IsEditorOpen) return;
        foreach (var row in rows)
            if (LabelLines.All(l => l.Row.Product.Id != row.Product.Id)) LabelLines.Add(new LabelLine(row));
        if (LabelLines.Count == 0) return;
        (ErrorMessage, StatusMessage) = (null, null);
        IsLabelsOpen = true;
    }

    private void CloseLabels()
    {
        LabelLines.Clear();
        IsLabelsOpen = false;
    }

    private async Task RefreshCanPrintLabelsAsync(CancellationToken cancellationToken)
    {
        var can = await _runner.QueryAsync(async (scope, ct) => scope.Find<IProductLabels>() is { } labels && await labels.CanPrintAsync(ct), cancellationToken);
        CanPrintLabels = can.IsSuccess && can.Value;
    }

    private async Task PrintLabelsAsync()
    {
        var requests = new List<ProductLabelRequest>(LabelLines.Count);
        foreach (var line in LabelLines)
        {
            if (!int.TryParse(line.CopiesText, NumberStyles.Integer, CultureInfo.CurrentCulture, out var copies) || copies is < 1 or > 100)
            {
                ErrorMessage = string.Format(CultureInfo.CurrentCulture, CatalogText.LabelCopiesInvalid, line.Name);
                StatusMessage = null;
                return;
            }

            requests.Add(new ProductLabelRequest(line.Row.Product.Id, copies));
        }

        var printed = await _runner.QueryAsync((scope, ct) => scope.Get<IProductLabels>().PrintAsync(requests, ct));
        if (!Accept(printed)) return;
        if (!printed.Value.IsSuccess)
        {
            ErrorMessage = printed.Value.ErrorMessage;
            StatusMessage = null;
            return;
        }

        CloseLabels();
        StatusMessage = string.Format(CultureInfo.CurrentCulture, CatalogText.LabelsPrinted, printed.Value.Labels, printed.Value.Products);
    }
}
