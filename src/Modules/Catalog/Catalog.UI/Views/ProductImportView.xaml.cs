using System.Windows;
using System.Windows.Controls;
using Catalog.UI.Resources;
using Catalog.UI.ViewModels;
using Microsoft.Win32;

namespace Catalog.UI.Views;

/// <summary>MISS-16c: the product import. All behaviour lives in <see cref="ProductImportViewModel"/>; the view only asks for file names.</summary>
public partial class ProductImportView : UserControl
{
    public ProductImportView() => InitializeComponent();

    private async void OnChooseFile(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ProductImportViewModel { IsBusy: false } vm) return;
        var dialog = new OpenFileDialog { Title = CatalogText.ImportChooseFile, Filter = $"{CatalogText.ImportFiles} (*.xlsx, *.csv)|*.xlsx;*.csv", CheckFileExists = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await vm.OpenFileAsync(dialog.FileName);
    }

    private async void OnSaveTemplate(object sender, RoutedEventArgs e)
    {
        if (DataContext is ProductImportViewModel { IsBusy: false } vm && AskWhere(CatalogText.ImportSaveTemplate, ProductImportViewModel.TemplateFileName) is { } path) await vm.SaveTemplateAsync(path);
    }

    private async void OnSaveWrongRows(object sender, RoutedEventArgs e)
    {
        if (DataContext is ProductImportViewModel { IsBusy: false } vm && AskWhere(CatalogText.ImportSaveWrongRows, vm.WrongRowsFileName) is { } path) await vm.SaveWrongRowsAsync(path);
    }

    private string? AskWhere(string title, string fileName)
    {
        var dialog = new SaveFileDialog { Title = title, FileName = fileName, Filter = "Excel (*.xlsx)|*.xlsx", AddExtension = true, DefaultExt = ".xlsx" };
        return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
    }
}
