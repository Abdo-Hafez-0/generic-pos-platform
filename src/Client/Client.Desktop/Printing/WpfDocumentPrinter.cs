using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Presentation.Printing;

namespace Client.Desktop.Printing;

/// <summary>
/// MISS-12d (owner's choice: the Windows print dialog): prints a <see cref="PrintableDocument"/> on A4. The person chooses the printer in
/// the usual Windows dialog - "Microsoft Print to PDF" makes a PDF -, WPF lays the document out (Arabic shaped and right to left when the
/// document says so) and each page gets "Page n of m" at its foot. Runs on the UI thread (the dialog is a window of the application).
/// </summary>
public sealed class WpfDocumentPrinter(ILogger<WpfDocumentPrinter>? logger = null) : IDocumentPrinter
{
    private readonly ILogger _logger = logger ?? NullLogger<WpfDocumentPrinter>.Instance;

    public Task<PrintOutcome> PrintAsync(PrintableDocument document, string jobName, CancellationToken cancellationToken = default)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null) return Task.FromResult(PrintOutcome.Failed("Printing needs the desktop application."));
        return dispatcher.CheckAccess() ? Task.FromResult(Print(document, jobName)) : dispatcher.InvokeAsync(() => Print(document, jobName)).Task;
    }

    private PrintOutcome Print(PrintableDocument document, string jobName)
    {
        try
        {
            var dialog = new PrintDialog();
            if (dialog.ShowDialog() != true) return PrintOutcome.Cancel();

            var flow = FlowDocumentBuilder.Build(document, new Size(dialog.PrintableAreaWidth, dialog.PrintableAreaHeight));
            var paginator = new NumberedPaginator(((IDocumentPaginatorSource)flow).DocumentPaginator, document);
            dialog.PrintDocument(paginator, jobName);
            return PrintOutcome.Done();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The document {Job} could not be printed.", jobName);
            return PrintOutcome.Failed($"The document could not be printed: {ex.Message}");
        }
    }

    /// <summary>Adds "Page n of m" at the foot of every page of the laid-out document.</summary>
    private sealed class NumberedPaginator : DocumentPaginator
    {
        private readonly DocumentPaginator _inner;
        private readonly PrintableDocument _document;

        public NumberedPaginator(DocumentPaginator inner, PrintableDocument document)
        {
            (_inner, _document) = (inner, document);
            _inner.ComputePageCount();
        }

        public override DocumentPage GetPage(int pageNumber)
        {
            var page = _inner.GetPage(pageNumber);
            var visual = new ContainerVisual();
            visual.Children.Add(page.Visual);
            var footer = new DrawingVisual();
            using (var dc = footer.RenderOpen())
            {
                var text = new FormattedText(string.Format(CultureInfo.CurrentCulture, _document.PageNumberFormat, pageNumber + 1, _inner.PageCount),
                    CultureInfo.CurrentCulture, _document.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                    new Typeface(FlowDocumentBuilder.FontFamilyName), 9, Brushes.Gray, 1.0);
                dc.DrawText(text, new Point((page.Size.Width - text.Width) / 2, page.Size.Height - FlowDocumentBuilder.Margin / 2 - text.Height));
            }

            visual.Children.Add(footer);
            return new DocumentPage(visual, page.Size, page.BleedBox, page.ContentBox);
        }

        public override bool IsPageCountValid => _inner.IsPageCountValid;
        public override int PageCount => _inner.PageCount;
        public override Size PageSize { get => _inner.PageSize; set => _inner.PageSize = value; }
        public override IDocumentPaginatorSource? Source => _inner.Source;
    }
}

/// <summary>
/// MISS-12d: lays a <see cref="PrintableDocument"/> out as a WPF <see cref="FlowDocument"/> for a page - the title, the shop's lines, then
/// each block; amounts lined up at the end of their column, tables with a header row and a bold total. Pure (no printer): tested on its own.
/// </summary>
public static class FlowDocumentBuilder
{
    public const string FontFamilyName = "Arial";

    /// <summary>The page margin, in device-independent pixels (about 1.6 cm).</summary>
    public const double Margin = 60;

    /// <summary>An A4 page in device-independent pixels (1/96 inch).</summary>
    public static readonly Size A4 = new(793.7, 1122.5);

    public static FlowDocument Build(PrintableDocument document, Size? page = null)
    {
        var size = page is { Width: > 0, Height: > 0 } p ? p : A4;
        var flow = new FlowDocument
        {
            PageWidth = size.Width,
            PageHeight = size.Height,
            PagePadding = new Thickness(Margin, Margin, Margin, Margin * 1.2),
            ColumnWidth = size.Width,   // one column across the page
            FontFamily = new FontFamily(FontFamilyName),
            FontSize = 11,
            Foreground = Brushes.Black,
            FlowDirection = document.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };

        foreach (var line in document.HeaderLines.Where(l => !string.IsNullOrWhiteSpace(l)))
            flow.Blocks.Add(new Paragraph(new Run(line)) { TextAlignment = TextAlignment.Center, Margin = new Thickness(0) });
        flow.Blocks.Add(new Paragraph(new Run(document.Title)) { FontSize = 17, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 12, 0, 12) });

        foreach (var block in document.Blocks)
        {
            switch (block)
            {
                case PrintableHeading heading:
                    flow.Blocks.Add(new Paragraph(new Run(heading.Text)) { FontSize = 13, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 10, 0, 4) });
                    break;
                case PrintableFields fields:
                    flow.Blocks.Add(Fields(fields));
                    break;
                case PrintableTable table:
                    flow.Blocks.Add(Table(table));
                    break;
            }
        }

        return flow;
    }

    private static Table Fields(PrintableFields fields)
    {
        var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 2, 0, 6) };
        table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
        table.Columns.Add(new TableColumn { Width = new GridLength(2, GridUnitType.Star) });
        var group = new TableRowGroup();
        foreach (var field in fields.Fields)
        {
            var row = new TableRow();
            row.Cells.Add(Cell(field.Label, false, field.Strong, Brushes.DimGray));
            row.Cells.Add(Cell(field.Value, false, field.Strong));
            group.Rows.Add(row);
        }

        table.RowGroups.Add(group);
        return table;
    }

    private static Table Table(PrintableTable source)
    {
        var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 6, 0, 6), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(0, 0, 0, 0.5) };
        foreach (var column in source.Columns) table.Columns.Add(new TableColumn { Width = new GridLength(column.Width, GridUnitType.Star) });

        var header = new TableRowGroup();
        var headerRow = new TableRow { Background = new SolidColorBrush(Color.FromRgb(0xEE, 0xEE, 0xEE)) };
        foreach (var column in source.Columns) headerRow.Cells.Add(Cell(column.Header, column.IsNumber, bold: true));
        header.Rows.Add(headerRow);
        table.RowGroups.Add(header);

        var body = new TableRowGroup();
        foreach (var values in source.Rows) body.Rows.Add(Row(source.Columns, values, bold: false));
        if (source.TotalRow is { } total) body.Rows.Add(Row(source.Columns, total, bold: true));
        table.RowGroups.Add(body);
        return table;
    }

    private static TableRow Row(IReadOnlyList<PrintableColumn> columns, IReadOnlyList<string> values, bool bold)
    {
        var row = new TableRow();
        for (var i = 0; i < columns.Count; i++)
        {
            var cell = Cell(i < values.Count ? values[i] : string.Empty, columns[i].IsNumber, bold);
            cell.BorderBrush = Brushes.LightGray;
            cell.BorderThickness = new Thickness(0, bold ? 1 : 0, 0, 0.5);
            row.Cells.Add(cell);
        }

        return row;
    }

    /// <summary>A cell; an amount is lined up at the end of its column (the end follows the reading direction).</summary>
    private static TableCell Cell(string text, bool number, bool bold = false, Brush? foreground = null)
        => new(new Paragraph(new Run(text))
        {
            Margin = new Thickness(0),
            TextAlignment = number ? TextAlignment.Right : TextAlignment.Left,
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            Foreground = foreground ?? Brushes.Black,
        })
        { Padding = new Thickness(4, 3, 4, 3) };
}
