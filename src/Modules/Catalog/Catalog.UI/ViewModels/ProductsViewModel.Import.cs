using System.Windows.Input;
using Catalog.Application.Security;
using Platform.Application.Abstractions.Authorization;

namespace Catalog.UI.ViewModels;

/// <summary>MISS-16c: "Import..." on the Products screen - the import takes the list's place until the person goes back to it.</summary>
public sealed partial class ProductsViewModel
{
    private bool _canImport, _isImportOpen;
    private ProductImportViewModel? _import;
    private ICommand? _openImportCommand;

    /// <summary>The signed-in person may add products.</summary>
    public bool CanImport { get => _canImport; private set => Set(ref _canImport, value); }

    public bool IsImportOpen { get => _isImportOpen; private set { if (Set(ref _isImportOpen, value)) Raise(nameof(IsImportClosed)); } }
    public bool IsImportClosed => !IsImportOpen;

    public ProductImportViewModel Import => _import ??= new ProductImportViewModel(_runner, CloseImportAsync);

    public ICommand OpenImportCommand => _openImportCommand ??= Command(() =>
    {
        CloseLabels();
        (ErrorMessage, StatusMessage) = (null, null);
        Import.Start();
        IsImportOpen = true;
        return Task.CompletedTask;
    }, () => CanImport && !IsEditorOpen && !IsImportOpen);

    /// <summary>Back to the list, read again when products (and perhaps categories and a unit) were added.</summary>
    private async Task CloseImportAsync(bool imported)
    {
        IsImportOpen = false;
        if (imported) await OnNavigatedToAsync();
    }

    private async Task RefreshCanImportAsync(CancellationToken cancellationToken)
    {
        var can = await _runner.QueryAsync((scope, ct) => scope.Get<IAuthorizationService>().IsAllowedAsync(CatalogCapabilities.CreateProduct, ct), cancellationToken);
        CanImport = can.IsSuccess && can.Value;
    }
}
