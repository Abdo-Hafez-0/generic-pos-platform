using System.Windows;
using System.Windows.Controls;
using Accounting.UI.Resources;
using Accounting.UI.ViewModels;
using Microsoft.Win32;

namespace Accounting.UI.Views;

/// <summary>The Profit screen. All behaviour lives in <see cref="ProfitViewModel"/>; the view only asks where to save the workbook.</summary>
public partial class ProfitView : UserControl
{
    public ProfitView() => InitializeComponent();

    /// <summary>MISS-13d: "Export to Excel..." - the file is chosen here, written by the view model.</summary>
    private async void OnExport(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ProfitViewModel vm) return;
        var dialog = new SaveFileDialog
        {
            Title = AccountingText.ExportExcel, FileName = vm.ExportFileName, Filter = "Excel (*.xlsx)|*.xlsx", AddExtension = true, DefaultExt = ".xlsx",
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await vm.ExportAsync(dialog.FileName);
    }
}
