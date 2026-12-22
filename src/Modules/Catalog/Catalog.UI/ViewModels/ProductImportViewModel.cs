using System.Globalization;
using System.IO;
using System.Windows.Input;
using Catalog.Application.Import;
using Catalog.Application.Security;
using Catalog.Contracts.Interfaces;
using Catalog.Contracts.Models;
using Catalog.UI.Resources;
using Platform.Application.Abstractions.Authorization;
using Platform.Application.Import;
using Platform.Core.Results;
using Platform.Presentation.Actions;
using Platform.Presentation.Mvvm;

namespace Catalog.UI.ViewModels;

/// <summary>A column of the file to choose from; <see cref="Index"/> is null for "(not in the file)".</summary>
public sealed record FileColumn(int? Index, string Text)
{
    /// <summary>What a screen reader hears for the choice of a closed box.</summary>
    public override string ToString() => Text;
}

/// <summary>A row of the file that may hold the headings.</summary>
public sealed record HeadingRow(int Index, string Text)
{
    public override string ToString() => Text;
}

/// <summary>What the import can fill in, and the column of the file chosen for it.</summary>
public sealed class ColumnMatch(ProductImportColumn column, IReadOnlyList<FileColumn> options, FileColumn chosen, Action changed) : System.ComponentModel.INotifyPropertyChanged
{
    private FileColumn _chosen = chosen;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public ProductImportColumn Column { get; } = column;
    public string Title { get; } = ProductImportTemplate.Heading(column);
    public IReadOnlyList<FileColumn> Options { get; } = options;

    public FileColumn Chosen
    {
        get => _chosen;
        set
        {
            if (value is null || value == _chosen) return;   // a list being replaced writes null back
            _chosen = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Chosen)));
            changed();
        }
    }
}

/// <summary>One row of the file as the preview shows it.</summary>
public sealed record ImportRowView(ProductImportRow Row, string ActionText, string Notes)
{
    public bool IsWrong => Row.Action == ProductImportAction.Wrong;
    public bool IsSkipped => Row.Action == ProductImportAction.Skip;
    public string? TaxCode => Row.Values.TaxRate?.Code;

    /// <summary>What a screen reader hears for the row.</summary>
    public override string ToString() => string.Join(CatalogText.ListSeparator, new[] { ActionText, Row.Values.Name ?? Row.Values.Sku, Notes }.Where(t => !string.IsNullOrEmpty(t)));
}

/// <summary>
/// MISS-16c (owner's choices 2026-12-22): "Import..." on the Products screen - choose an Excel or CSV file (or save the template first), match its
/// columns, see what each row would do, then import the good rows; the wrong ones can be saved as a workbook to correct and import again.
/// Every change of a choice checks the file again; nothing is saved before Import. The view only asks for file names.
/// </summary>
public sealed class ProductImportViewModel : ViewModelBase
{
    private const int HeadingRowsOffered = 10;

    private readonly IUiActionRunner _runner;
    private readonly Func<bool, Task> _closed;

    private TableFile? _file;
    private string _fileName = string.Empty;
    private ProductImportPreview? _preview;
    private ProductImportResult? _result;
    private IReadOnlyList<HeadingRow> _headingRows = [];
    private HeadingRow? _headingRow;
    private IReadOnlyList<ColumnMatch> _columns = [];
    private IReadOnlyList<ImportWarehouse> _warehouses = [];
    private ImportWarehouse? _warehouse;
    private IReadOnlyList<ImportRowView> _rows = [];
    private bool _updateExisting, _canUpdateExisting, _onlyWrong, _isImporting, _checking, _checkAgain, _importedSomething;

    /// <param name="closed">Called when the person leaves the import; true when something was imported (the list must be read again).</param>
    public ProductImportViewModel(IUiActionRunner runner, Func<bool, Task> closed)
    {
        _runner = runner;
        _closed = closed;
        ImportCommand = Command(ImportAsync, () => CanImport);
        CloseCommand = Command(async () =>
        {
            var imported = _importedSomething;
            Reset();
            await _closed(imported);
        });
    }

    public ICommand ImportCommand { get; }
    public ICommand CloseCommand { get; }

    // ---- where the person is

    public bool HasFile => _file is not null;
    public bool NoFile => !HasFile;

    /// <summary>A file is chosen and not imported yet: its columns and choices can be changed.</summary>
    public bool IsReviewing => HasFile && !IsDone;
    public bool IsDone => _result is not null;
    public bool IsImporting { get => _isImporting; private set { if (Set(ref _isImporting, value)) Raise(nameof(CanChoose)); } }

    /// <summary>The choices are open; they close while the import saves.</summary>
    public bool CanChoose => !IsImporting;

    public string FileName { get => _fileName; private set => Set(ref _fileName, value); }

    // ---- the choices

    public IReadOnlyList<HeadingRow> HeadingRows { get => _headingRows; private set => Set(ref _headingRows, value); }

    public HeadingRow? HeadingRow
    {
        get => _headingRow;
        set
        {
            if (value is null || _file is null || !Set(ref _headingRow, value)) return;
            ShowColumns(new ProductImportLayout(value.Index, ProductImportColumns.Match(_file.Rows[value.Index])));
            _ = CheckAgainAsync();
        }
    }

    public IReadOnlyList<ColumnMatch> Columns { get => _columns; private set => Set(ref _columns, value); }

    public bool SkipExisting { get => !_updateExisting; set { if (value) SetUpdateExisting(false); } }
    public bool UpdateExisting { get => _updateExisting; set { if (value) SetUpdateExisting(true); } }

    /// <summary>The signed-in person may edit products (else those in the shop can only be skipped).</summary>
    public bool CanUpdateExisting { get => _canUpdateExisting; private set => Set(ref _canUpdateExisting, value); }

    public IReadOnlyList<ImportWarehouse> Warehouses { get => _warehouses; private set => Set(ref _warehouses, value); }

    /// <summary>Takes the opening stock of the new products.</summary>
    public ImportWarehouse? Warehouse { get => _warehouse; set { if (Set(ref _warehouse, value)) Raise(nameof(NeedsWarehouse)); } }

    public bool HasOpeningStock => _preview is { HasOpeningStock: true };
    public bool NeedsWarehouse => HasOpeningStock && Warehouse is null;

    // ---- the preview

    public IReadOnlyList<ImportRowView> Rows { get => _rows; private set => Set(ref _rows, value); }

    public bool ShowAllRows { get => !_onlyWrong; set { if (value) SetOnlyWrong(false); } }
    public bool ShowWrongRows { get => _onlyWrong; set { if (value) SetOnlyWrong(true); } }

    public bool HasWrongRows => _preview is not null && _preview.Count(ProductImportAction.Wrong) > 0;

    /// <summary>"120 to add, 3 to update, 5 to skip, 2 wrong", or after the import what was done.</summary>
    public string? Summary
    {
        get
        {
            if (_preview is null) return null;
            var format = IsDone ? CatalogText.ImportDone : CatalogText.ImportSummary;
            return Format(format, _preview.Count(ProductImportAction.Add), _preview.Count(ProductImportAction.Update), _preview.Count(ProductImportAction.Skip), _preview.Count(ProductImportAction.Wrong));
        }
    }

    /// <summary>What the import adds besides products, or after it how many products got their opening stock.</summary>
    public string? Notes
    {
        get
        {
            if (_result is { } done) return done.StockedProducts > 0 && Warehouse is { } to ? Format(CatalogText.ImportStocked, done.StockedProducts, to.Name) : null;
            if (_preview is null) return null;
            var notes = new List<string>();
            if (_preview.NewCategories.Count > 0)
            {
                var names = string.Join(CatalogText.ListSeparator, _preview.NewCategories.Take(8)) + (_preview.NewCategories.Count > 8 ? " ..." : string.Empty);
                notes.Add(Format(CatalogText.ImportNewCategories, _preview.NewCategories.Count, names));
            }

            if (_preview.NewUnit is { } unit) notes.Add(Format(CatalogText.ImportNewUnit, unit));
            return notes.Count == 0 ? null : string.Join(" ", notes);
        }
    }

    /// <summary>The columns this person may not import, in plain words, or null.</summary>
    public string? NotAllowed => IsReviewing && _preview is { NotAllowed.Count: > 0 } p
        ? Format(CatalogText.ImportError_ColumnNotAllowed, string.Join(CatalogText.ListSeparator, p.NotAllowed.Select(ProductImportTemplate.Heading)))
        : null;

    public string ImportText => Format(CatalogText.ImportProducts, _preview?.GoodRows.Count() ?? 0);

    public bool CanImport => IsReviewing && !IsImporting && _preview is { NotAllowed.Count: 0 } p && p.GoodRows.Any() && !NeedsWarehouse;

    // ---- files (their names are asked for in the view)

    public static string TemplateFileName => CatalogText.ImportTemplateFile + ".xlsx";

    /// <summary>The wrong rows' workbook stands beside the file it came from: "price list - wrong rows.xlsx".</summary>
    public string WrongRowsFileName => Path.GetFileNameWithoutExtension(FileName) + " - " + CatalogText.ImportWrongRowsFile + ".xlsx";

    public Task SaveTemplateAsync(string path) => BusyAsync(() => SaveAsync(path, ProductImportTemplate.Create()));

    public Task SaveWrongRowsAsync(string path) => BusyAsync(async () =>
    {
        if (_file is { } file && _preview is { } preview && Layout() is { } layout && ProductImportWrongRows.Create(file, layout, preview) is { } workbook)
            await SaveAsync(path, workbook);
    });

    /// <summary>Reads the file, guesses its columns and shows what the import would do.</summary>
    public async Task OpenFileAsync(string path)
    {
        var opened = false;
        await BusyAsync(async () =>
        {
            var read = await Task.Run(() => Read(path));
            if (!Take(read)) return;   // the file before it stays

            var choices = await _runner.QueryAsync(async (scope, ct) => (
                CanUpdate: await scope.Get<IAuthorizationService>().IsAllowedAsync(CatalogCapabilities.EditProduct, ct),
                Warehouses: scope.Find<IProductImportStock>() is { } stock ? await stock.ListWarehousesAsync(ct) : []));
            if (!Take(choices)) return;

            Reset();
            _file = read.Value;
            FileName = Path.GetFileName(path);
            CanUpdateExisting = choices.Value.CanUpdate;
            Warehouses = choices.Value.Warehouses;
            Warehouse = Warehouses.Count == 1 ? Warehouses[0] : null;
            var layout = ProductImportColumns.Guess(read.Value);
            HeadingRows = read.Value.Rows.Take(Math.Max(HeadingRowsOffered, layout.HeaderIndex + 1)).Select((r, i) => new HeadingRow(i, Describe(r))).ToList();
            _headingRow = HeadingRows[layout.HeaderIndex];
            ShowColumns(layout);
            opened = true;
        });
        RaiseAll();
        if (opened) await CheckAgainAsync();
    }

    /// <summary>A file open in Excel can still be read.</summary>
    private static Result<TableFile> Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > TableFileReader.MaxBytes) return Result.Failure<TableFile>(TableFileReader.TooLarge);
            using var content = new MemoryStream();
            stream.CopyTo(content);
            return TableFileReader.Read(content.ToArray());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Failure<TableFile>(Error.Failure("Catalog.Import.FileNotOpened", ex.Message));
        }
    }

    private async Task SaveAsync(string path, byte[] workbook)
    {
        StatusMessage = null;
        try
        {
            await File.WriteAllBytesAsync(path, workbook);
            StatusMessage = Format(CatalogText.ImportFileSaved, Path.GetFileName(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = Format(CatalogText.ImportFileNotSaved, ex.Message);
        }
    }

    // ---- checking and importing (off the UI thread: a long list takes seconds)

    /// <summary>Checks the file with the choices as they are now; a choice made meanwhile starts one more check.</summary>
    private async Task CheckAgainAsync()
    {
        if (_checking)
        {
            _checkAgain = true;
            return;
        }

        _checking = true;
        try
        {
            do
            {
                _checkAgain = false;
                await BusyAsync(CheckAsync);
            }
            while (_checkAgain);
        }
        finally
        {
            _checking = false;
        }
    }

    private async Task CheckAsync()
    {
        if (_file is not { } file || Layout() is not { } layout) return;
        StatusMessage = null;
        var query = new CheckProductImportQuery(file, layout, UpdateExisting ? ExistingProducts.Update : ExistingProducts.Skip);
        var reviewed = await Task.Run(() => _runner.RunAsync((scope, ct) => scope.Get<CheckProductImportQueryHandler>().HandleAsync(query, ct)));
        Show(Take(reviewed) ? reviewed.Value : null);
    }

    private async Task ImportAsync()
    {
        if (_file is not { } file || Layout() is not { } layout || !CanImport) return;
        var command = new ImportProductsCommand(file, layout, UpdateExisting ? ExistingProducts.Update : ExistingProducts.Skip, HasOpeningStock ? Warehouse?.WarehouseId : null, FileName);
        StatusMessage = null;
        IsImporting = true;
        try
        {
            var done = await Task.Run(() => _runner.RunAsync((scope, ct) => scope.Get<ImportProductsCommandHandler>().HandleAsync(command, ct)));
            if (!Take(done)) return;
            _result = done.Value;
            _importedSomething = true;
            _onlyWrong = done.Value.Wrong > 0;   // what is left to do
            Show(done.Value.Preview);
        }
        finally
        {
            IsImporting = false;
            RaiseAll();
        }
    }

    private ProductImportLayout? Layout() => _headingRow is { } heading
        ? new ProductImportLayout(heading.Index, Columns.Where(c => c.Chosen.Index is not null).ToDictionary(c => c.Column, c => c.Chosen.Index!.Value))
        : null;

    // ---- showing

    private void ShowColumns(ProductImportLayout layout)
    {
        var file = _file!;
        var headings = file.Rows[layout.HeaderIndex];
        var width = file.Rows.Max(r => r.Cells.Count);
        var none = new FileColumn(null, CatalogText.ImportNotInFile);
        var options = new List<FileColumn>(width + 1) { none };
        for (var i = 0; i < width; i++) options.Add(new FileColumn(i, headings.Cell(i) is { Length: > 0 } text ? text : Format(CatalogText.ImportColumnLetter, Letters(i))));
        Columns = Enum.GetValues<ProductImportColumn>()
            .Select(c => new ColumnMatch(c, options, layout.Columns.TryGetValue(c, out var at) ? options[at + 1] : none, () => _ = CheckAgainAsync())).ToList();
    }

    private void Show(ProductImportPreview? preview)
    {
        _preview = preview;
        if (!HasWrongRows) _onlyWrong = false;
        FillRows();
        RaiseAll();
    }

    private void FillRows()
        => Rows = (_preview?.Rows ?? []).Where(r => !_onlyWrong || r.Action == ProductImportAction.Wrong).Select(r => new ImportRowView(r, Describe(r.Action),
            r.Problems.Count > 0 ? string.Join(" ", r.Problems.Select(p => p.Describe())) : r is { StockLeftAlone: true, Action: ProductImportAction.Update } ? CatalogText.ImportStockLeftAlone : string.Empty)).ToList();

    private string Describe(ProductImportAction action) => action switch
    {
        ProductImportAction.Add => IsDone ? CatalogText.ImportAdded : CatalogText.ImportAdd,
        ProductImportAction.Update => IsDone ? CatalogText.ImportUpdated : CatalogText.ImportUpdate,
        ProductImportAction.Skip => IsDone ? CatalogText.ImportSkipped : CatalogText.ImportSkip,
        _ => CatalogText.ImportWrong,
    };

    private static string Describe(TableRow row)
    {
        var text = string.Join(CatalogText.ListSeparator, row.Cells.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()));
        return Format(CatalogText.ImportHeadingRow, row.Number, text.Length > 60 ? text[..60] + "..." : text);
    }

    private static string Letters(int index)
    {
        var letters = string.Empty;
        for (var n = index + 1; n > 0; n = (n - 1) / 26) letters = (char)('A' + (n - 1) % 26) + letters;
        return letters;
    }

    private void SetUpdateExisting(bool update)
    {
        if (_updateExisting == update) return;
        _updateExisting = update;
        Raise(nameof(SkipExisting));
        Raise(nameof(UpdateExisting));
        _ = CheckAgainAsync();
    }

    private void SetOnlyWrong(bool only)
    {
        if (_onlyWrong == only) return;
        _onlyWrong = only;
        Raise(nameof(ShowAllRows));
        Raise(nameof(ShowWrongRows));
        FillRows();
    }

    private void Reset()
    {
        (_file, _preview, _result, _headingRow, _updateExisting, _onlyWrong) = (null, null, null, null, false, false);
        (FileName, HeadingRows, Columns, Rows) = (string.Empty, [], [], []);
        (Warehouses, Warehouse) = ([], null);
        (ErrorMessage, StatusMessage) = (null, null);
        RaiseAll();
    }

    /// <summary>For the next opening of the import (this one's result was told).</summary>
    public void Start()
    {
        Reset();
        _importedSomething = false;
    }

    private void RaiseAll() => Raise(string.Empty);

    /// <summary>As Accept, in the person's language: the file reader's and the import's own refusals have a sentence in CatalogText.</summary>
    private bool Take(Result result)
    {
        if (result.IsSuccess) return true;
        var error = result.Error;
        var known = error.Code.StartsWith("Platform.Import.", StringComparison.Ordinal) || error.Code.StartsWith("Catalog.Import.", StringComparison.Ordinal)
            ? CatalogText.ResourceManager.GetString("ImportError_" + error.Code[(error.Code.LastIndexOf('.') + 1)..], CatalogText.Culture ?? CultureInfo.CurrentUICulture)
            : null;
        ErrorMessage = known is null ? error.Description : Format(known, error.Description);
        StatusMessage = null;
        return false;
    }

    private static string Format(string format, params object[] values) => string.Format(CultureInfo.CurrentCulture, format, values);
}
