using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Client.Desktop.Themes;

namespace UI.Tests;

/// <summary>
/// The items of a drop-down or a list that shows one property of its data (DisplayMemberPath) are announced to screen readers by that text,
/// not by the data's ToString() (found 2026-12-21: the receiving warehouse box said "ReceivingWarehouseDto { WarehouseId = ..., Name = Main store }").
/// </summary>
public sealed class ItemNamesForScreenReadersTests
{
    private sealed record Warehouse(Guid WarehouseId, string Code, string Name);

    private sealed record Wrapped(Warehouse Inner);

    [Fact]
    public void The_converter_reads_the_display_property_and_its_path()
    {
        var converter = new ItemNameConverter();
        var main = new Warehouse(Guid.NewGuid(), "MAIN", "Main store");

        Assert.Equal("Main store", converter.Convert([main, "Name"], typeof(string), null, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("MAIN", converter.Convert([new Wrapped(main), "Inner.Code"], typeof(string), null, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("plain", converter.Convert(["plain", null!], typeof(string), null, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(string.Empty, converter.Convert([null!, "Name"], typeof(string), null, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Combo_box_and_list_box_items_are_named_by_the_text_shown_under_the_theme()
    {
        var names = WpfThread.Run(() =>
        {
            var items = new[] { new Warehouse(Guid.NewGuid(), "BACK", "Back room"), new Warehouse(Guid.NewGuid(), "MAIN", "Main store") };
            var combo = new ComboBox { ItemsSource = items, DisplayMemberPath = "Name" };
            var list = new ListBox { ItemsSource = items, DisplayMemberPath = "Code" };
            var window = new Window { Content = new StackPanel { Children = { combo, list } }, Width = 300, Height = 300, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Left = -10000 };
            window.Show();
            try
            {
                combo.IsDropDownOpen = true;
                combo.UpdateLayout();
                list.UpdateLayout();
                var comboItem = (ComboBoxItem)combo.ItemContainerGenerator.ContainerFromIndex(1);
                var listItem = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
                return (AutomationProperties.GetName(comboItem), AutomationProperties.GetName(listItem));
            }
            finally
            {
                combo.IsDropDownOpen = false;
                window.Close();
            }
        });

        Assert.Equal(("Main store", "BACK"), names);
    }
}
