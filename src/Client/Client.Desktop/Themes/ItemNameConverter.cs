using System.Globalization;
using System.Reflection;
using System.Windows.Data;

namespace Client.Desktop.Themes;

/// <summary>
/// The name screen readers hear for an item of a list or drop-down that shows one property of its data (DisplayMemberPath): that
/// property's text - not the data's ToString(), which for a record is "WarehouseDto { Id = ..., Name = Main store }". Values: the item's
/// data, the list's DisplayMemberPath. Applied to every ComboBoxItem and ListBoxItem by Controls.xaml; a screen's own name wins.
/// </summary>
public sealed class ItemNameConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        var item = values.Length > 0 ? values[0] : null;
        var path = values.Length > 1 ? values[1] as string : null;
        if (item is null) return string.Empty;
        if (item is string text) return text;
        if (string.IsNullOrWhiteSpace(path)) return item.ToString() ?? string.Empty;

        object? value = item;
        foreach (var part in path.Split('.'))
        {
            if (value is null) break;
            value = value.GetType().GetProperty(part, BindingFlags.Public | BindingFlags.Instance)?.GetValue(value);
        }

        return value is null ? item.ToString() ?? string.Empty : System.Convert.ToString(value, culture) ?? string.Empty;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
