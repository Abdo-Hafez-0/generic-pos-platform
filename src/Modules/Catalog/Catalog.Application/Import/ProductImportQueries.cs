using System.Globalization;
using Platform.Application.Export;
using Platform.Application.Import;
using Platform.Core.Results;

namespace Catalog.Application.Import;

/// <summary>MISS-16: checks a product file against the shop with the columns the person confirmed. Nothing is saved.</summary>
public sealed record CheckProductImportQuery(TableFile File, ProductImportLayout Layout, ExistingProducts Existing);

public sealed class CheckProductImportQueryHandler(ProductImportReview review)
{
    public async Task<Result<ProductImportPreview>> HandleAsync(CheckProductImportQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var reviewed = await review.RunAsync(query.File, query.Layout, query.Existing, cancellationToken);
        return reviewed.IsSuccess ? Result.Success(reviewed.Value.Preview) : Result.Failure<ProductImportPreview>(reviewed.Error);
    }
}

/// <summary>MISS-16 (owner, 2026-12-22): the ready-made workbook to fill in, in the person's language - an empty product sheet and one that explains its columns.</summary>
public static class ProductImportTemplate
{
    public static byte[] Create()
    {
        var columns = Enum.GetValues<ProductImportColumn>();
        var arabic = Language.TextInfo.IsRightToLeft;
        var book = new XlsxWorkbook();
        // Excel would drop a code's leading zeros
        book.AddSheet(ProductImportText.TemplateSheet, columns.Select(Heading).ToList(), arabic, [(int)ProductImportColumn.Sku, (int)ProductImportColumn.Barcode]);
        var help = book.AddSheet(ProductImportText.HelpSheet, [ProductImportText.HelpColumn, ProductImportText.HelpMeaning, ProductImportText.HelpExample], arabic);
        foreach (var column in columns) book.AddRow(help, Heading(column), Text("Help", column), Text("Example", column));
        return book.ToBytes();
    }

    /// <summary>A column's name in the person's language, as the template heads it.</summary>
    public static string Heading(ProductImportColumn column) => Text("Column", column);

    /// <summary>The screen language: the desktop keeps it in the resource classes, not in the thread (UiCulture), as a person can change it while the app runs.</summary>
    internal static CultureInfo Language => ProductImportText.Culture ?? CultureInfo.CurrentUICulture;

    private static string Text(string prefix, ProductImportColumn column) => ProductImportText.ResourceManager.GetString(prefix + column, Language) ?? column.ToString();
}
