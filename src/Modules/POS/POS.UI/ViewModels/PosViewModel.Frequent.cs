using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using POS.Application.Queries;
using POS.UI.Resources;

namespace POS.UI.ViewModels;

/// <summary>MISS-14b: one of the till's frequent-seller buttons: the product's name and its price.</summary>
public sealed record FrequentRow(POSProductSuggestion Product)
{
    public string Name => Product.Name;
    public string PriceText => Product.Price.ToString("N2", CultureInfo.CurrentCulture);
}

/// <summary>
/// MISS-14b (owner, 2026-12-19): the frequent sellers - a strip of <see cref="GetFrequentSellersQueryHandler.Count"/> large buttons between
/// the search box and the cart, the most sold products of the last 30 days, worked out automatically when a till opens (or is resumed) and
/// again after a sale once <see cref="FrequentRefresh"/> has passed. A tap adds one of the product.
/// </summary>
public sealed partial class PosViewModel
{
    /// <summary>How long the frequent sellers are kept before they are worked out again (after the next sale).</summary>
    public static TimeSpan FrequentRefresh { get; set; } = TimeSpan.FromMinutes(30);

    private DateTime? _frequentLoadedAt;
    private ICommand? _addFrequentCommand;

    public ObservableCollection<FrequentRow> FrequentSellers { get; } = [];

    /// <summary>The strip is shown (a till is open and something was sold in the last 30 days).</summary>
    public bool HasFrequentSellers => HasOpenSession && FrequentSellers.Count > 0;

    /// <summary>A tap on a frequent seller: one of it is added to the cart.</summary>
    public ICommand AddFrequentCommand => _addFrequentCommand ??= Command<FrequentRow>(AddFrequentAsync, row => row is not null && HasOpenSession);

    /// <summary>Works the frequent sellers out again - always (<paramref name="force"/>), or once they are older than <see cref="FrequentRefresh"/>.</summary>
    internal async Task RefreshFrequentAsync(bool force, CancellationToken cancellationToken = default)
    {
        if (!HasOpenSession)
        {
            FrequentSellers.Clear();
            Raise(nameof(HasFrequentSellers));
            return;
        }

        if (!force && _frequentLoadedAt is { } at && DateTime.UtcNow - at < FrequentRefresh) return;
        var found = await _runner.RunAsync((scope, ct) => scope.Get<GetFrequentSellersQueryHandler>().HandleAsync(new GetFrequentSellersQuery(), ct), cancellationToken);
        if (found.IsFailure) return;   // the strip is a help, not a must: a failure leaves it as it was
        _frequentLoadedAt = DateTime.UtcNow;
        FrequentSellers.Clear();
        foreach (var product in found.Value) FrequentSellers.Add(new FrequentRow(product));
        Raise(nameof(HasFrequentSellers));
    }

    private async Task AddFrequentAsync(FrequentRow? row)
    {
        if (row is null) return;
        CloseSuggestions();
        var quantity = QuantityText;
        _productCode = row.Product.Sku;
        Raise(nameof(ProductCode));
        QuantityText = "1";   // owner: a frequent seller adds one
        await AddProductAsync();
        if (ErrorMessage is null) StatusMessage = string.Format(CultureInfo.CurrentCulture, PosText.SuggestionAdded, row.Product.Name);
        else
        {
            QuantityText = quantity;
            ProductCode = string.Empty;
        }
    }
}
