using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using POS.Application.Queries;
using POS.UI.Resources;

namespace POS.UI.ViewModels;

/// <summary>MISS-14a: a product suggested under the till's search box, with its texts.</summary>
public sealed record SuggestionRow(POSProductSuggestion Product)
{
    public string Name => Product.Name;

    /// <summary>"SKU · barcode" (kept in its order in Arabic).</summary>
    public string CodesText => "\u200E" + (Product.Barcode is { } b && b != Product.Sku ? $"{Product.Sku} · {b}" : Product.Sku) + "\u200E";

    public string PriceText => Product.Price.ToString("N2", CultureInfo.CurrentCulture);
}

/// <summary>
/// MISS-14a (owner, 2026-12-19): search as you type. A short pause after the cashier stops typing (<see cref="SuggestionDelay"/>), the
/// products matching the box (name, SKU or barcode, similar spellings too) are shown under it; choosing one adds it with the quantity typed.
/// Enter still adds the exact code typed (or scanned) at once - or the suggestion picked with the arrow keys. Each new keystroke cancels the
/// search still waiting; an answer that comes after the text changed again is dropped.
/// </summary>
public sealed partial class PosViewModel
{
    /// <summary>How long the till waits after the last keystroke before it searches.</summary>
    public static TimeSpan SuggestionDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    private CancellationTokenSource? _suggestionWait;
    private bool _isSuggestionsOpen;
    private SuggestionRow? _highlighted;
    private ICommand? _chooseSuggestionCommand;
    private ICommand? _closeSuggestionsCommand;
    private ICommand? _nextSuggestionCommand;
    private ICommand? _previousSuggestionCommand;

    public ObservableCollection<SuggestionRow> Suggestions { get; } = [];

    /// <summary>The suggestions are shown under the search box.</summary>
    public bool IsSuggestionsOpen
    {
        get => _isSuggestionsOpen;
        set { if (Set(ref _isSuggestionsOpen, value) && !value) Highlighted = null; }
    }

    /// <summary>The suggestion picked with the arrow keys (Enter adds it).</summary>
    public SuggestionRow? Highlighted { get => _highlighted; set => Set(ref _highlighted, value); }

    /// <summary>Adds the chosen suggestion (click, tap, or Enter on it) with the quantity typed.</summary>
    public ICommand ChooseSuggestionCommand => _chooseSuggestionCommand ??= Command<SuggestionRow>(ChooseAsync, row => row is not null && HasOpenSession);

    public ICommand CloseSuggestionsCommand => _closeSuggestionsCommand ??= Command(() => { CloseSuggestions(); return Task.CompletedTask; });

    /// <summary>The Down and Up keys in the search box.</summary>
    public ICommand NextSuggestionCommand => _nextSuggestionCommand ??= Command(() => { MoveHighlight(1); return Task.CompletedTask; });
    public ICommand PreviousSuggestionCommand => _previousSuggestionCommand ??= Command(() => { MoveHighlight(-1); return Task.CompletedTask; });

    /// <summary>A task the tests can wait on: the search started by the last keystroke.</summary>
    internal Task PendingSuggestions { get; private set; } = Task.CompletedTask;

    private void ScheduleSuggestions()
    {
        _suggestionWait?.Cancel();
        var text = ProductCode.Trim();
        if (!HasOpenSession || text.Length < SuggestProductsQueryHandler.MinimumLength)
        {
            CloseSuggestions();
            return;
        }

        var wait = _suggestionWait = new CancellationTokenSource();
        PendingSuggestions = SuggestAfterPauseAsync(text, wait.Token);
    }

    private async Task SuggestAfterPauseAsync(string text, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(SuggestionDelay, cancellationToken);
            var found = await _runner.RunAsync((scope, ct) => scope.Get<SuggestProductsQueryHandler>().HandleAsync(new SuggestProductsQuery(text), ct), cancellationToken);
            if (cancellationToken.IsCancellationRequested || ProductCode.Trim() != text) return;   // typed on meanwhile
            Suggestions.Clear();
            if (found.IsSuccess)
                foreach (var product in found.Value) Suggestions.Add(new SuggestionRow(product));
            Highlighted = null;
            IsSuggestionsOpen = Suggestions.Count > 0;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void CloseSuggestions()
    {
        _suggestionWait?.Cancel();
        IsSuggestionsOpen = false;
        Suggestions.Clear();
    }

    /// <summary>The arrow keys in the search box: the next (<paramref name="step"/> 1) or previous (-1) suggestion.</summary>
    public void MoveHighlight(int step)
    {
        if (!IsSuggestionsOpen || Suggestions.Count == 0) return;
        var at = Highlighted is null ? (step > 0 ? -1 : Suggestions.Count) : Suggestions.IndexOf(Highlighted);
        Highlighted = Suggestions[Math.Clamp(at + step, 0, Suggestions.Count - 1)];
    }

    private async Task ChooseAsync(SuggestionRow? row)
    {
        if (row is null) return;
        CloseSuggestions();
        _productCode = row.Product.Sku;   // without searching again
        Raise(nameof(ProductCode));
        await AddProductAsync();
        if (ErrorMessage is null) StatusMessage = string.Format(CultureInfo.CurrentCulture, PosText.SuggestionAdded, row.Product.Name);
    }
}
