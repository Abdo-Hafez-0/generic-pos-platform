using System.Windows;
using System.Windows.Controls;
using Catalog.UI.ViewModels;

namespace Catalog.UI.Views;

/// <summary>The products screen. All behaviour lives in <see cref="ProductsViewModel"/>; the view only hands over the rows chosen in the list.</summary>
public partial class ProductsView : UserControl
{
    public ProductsView() => InitializeComponent();

    /// <summary>MISS-15a: "Print labels..." - the products chosen in the list (one, or several with Ctrl / Shift) go to the labels panel.</summary>
    private void OnPrintLabels(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ProductsViewModel vm) return;
        var chosen = ProductGrid.SelectedItems.OfType<ProductRow>().ToList();
        if (chosen.Count == 0 && vm.Selected is { } one) chosen.Add(one);
        vm.AddLabels(chosen);
    }
}
