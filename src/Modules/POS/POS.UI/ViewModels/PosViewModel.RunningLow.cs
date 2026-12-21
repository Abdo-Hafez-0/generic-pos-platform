using System.Globalization;
using POS.Application.Queries;
using POS.Contracts.Models;
using POS.UI.Resources;

namespace POS.UI.ViewModels;

/// <summary>
/// MISS-14c (owner, 2026-12-19): when a product added to the cart (typed, scanned, suggested or tapped) leaves its reorder level or fewer in
/// the till's warehouse, a short notice says so with what is left; the next product added or the next sale clears it.
/// </summary>
public sealed partial class PosViewModel
{
    private string? _runningLowNotice;

    /// <summary>"Only 3 of Cola 330ml left in stock." (null: nothing running low).</summary>
    public string? RunningLowNotice
    {
        get => _runningLowNotice;
        private set { if (Set(ref _runningLowNotice, value)) Raise(nameof(HasRunningLowNotice)); }
    }

    public bool HasRunningLowNotice => RunningLowNotice is not null;

    /// <summary>After the cart changed from <paramref name="before"/>: the product whose quantity grew is checked against its level.</summary>
    private async Task CheckRunningLowAsync(IReadOnlyList<POSCartItemResult> before)
    {
        RunningLowNotice = null;
        if (_cartId is not { } cartId) return;
        var grown = Items.FirstOrDefault(now => now.Quantity > before.Where(b => b.ProductId == now.ProductId).Sum(b => b.Quantity));
        if (grown is null) return;

        var productId = grown.ProductId;
        var low = await _runner.QueryAsync((scope, ct) => scope.Get<GetRunningLowNoticeQueryHandler>().HandleAsync(new GetRunningLowNoticeQuery(cartId, productId), ct));
        if (!low.IsSuccess || low.Value is not { } running) return;   // a help, not a must
        RunningLowNotice = running.Left <= 0m
            ? string.Format(CultureInfo.CurrentCulture, PosText.RunningLowNone, running.ProductName)
            : string.Format(CultureInfo.CurrentCulture, PosText.RunningLow, running.Left.ToString("0.###", CultureInfo.CurrentCulture), running.ProductName);
    }
}
