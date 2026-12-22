using Catalog.Domain.Enums;

namespace Catalog.Application.Commands;

public static class BarcodeFormats
{
    /// <summary>The barcode format from its shape (the format is descriptive; the value is what scanners match).</summary>
    public static BarcodeFormat Guess(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.All(char.IsAsciiDigit)
            ? value.Length switch { 13 => BarcodeFormat.EAN13, 8 => BarcodeFormat.EAN8, 12 => BarcodeFormat.UPC, _ => BarcodeFormat.Code128 }
            : BarcodeFormat.Code128;
    }
}
