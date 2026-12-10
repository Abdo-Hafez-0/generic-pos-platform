namespace Platform.Presentation.Printing;

/// <summary>
/// MISS-12d: a page document (A4) to print - written by a screen in the language it shows, laid out and printed by the desktop
/// (<see cref="IDocumentPrinter"/>). Reusable for any report: a title, the shop's lines on top, then blocks (headings, label-value fields,
/// tables), page numbers added by the printer. <see cref="RightToLeft"/>: the pages read right to left (Arabic).
/// </summary>
public sealed record PrintableDocument(string Title, IReadOnlyList<string> HeaderLines, IReadOnlyList<PrintableBlock> Blocks, bool RightToLeft = false)
{
    /// <summary>The words of "Page {0} of {1}" in the document's language.</summary>
    public string PageNumberFormat { get; init; } = "Page {0} of {1}";
}

/// <summary>One part of a printable document.</summary>
public abstract record PrintableBlock;

/// <summary>A heading inside the document.</summary>
public sealed record PrintableHeading(string Text) : PrintableBlock;

/// <summary>Label - value lines (e.g. "Customer  C001 Sara Ahmed"); <see cref="PrintableField.Strong"/> prints the line in bold.</summary>
public sealed record PrintableFields(IReadOnlyList<PrintableField> Fields) : PrintableBlock;

public sealed record PrintableField(string Label, string Value, bool Strong = false);

/// <summary>A table: its columns, its rows (one text per column) and an optional bold last row (a total).</summary>
public sealed record PrintableTable(IReadOnlyList<PrintableColumn> Columns, IReadOnlyList<IReadOnlyList<string>> Rows, IReadOnlyList<string>? TotalRow = null) : PrintableBlock;

/// <summary>A table column: its header, its share of the width, and whether it holds amounts (lined up at their end).</summary>
public sealed record PrintableColumn(string Header, double Width = 1, bool IsNumber = false);

/// <summary>What happened to a print: printed, cancelled by the person in the print dialog, or failed (a plain sentence).</summary>
public sealed record PrintOutcome(bool Printed, bool Cancelled, string? ErrorMessage)
{
    public static PrintOutcome Done() => new(true, false, null);
    public static PrintOutcome Cancel() => new(false, true, null);
    public static PrintOutcome Failed(string message) => new(false, false, message);
}

/// <summary>
/// MISS-12d (owner's choice: the Windows print dialog - any printer, a PDF through "Microsoft Print to PDF"): prints a
/// <see cref="PrintableDocument"/> on A4. Implemented by the desktop; a screen holds it as a singleton (null where there is no desktop).
/// </summary>
public interface IDocumentPrinter
{
    Task<PrintOutcome> PrintAsync(PrintableDocument document, string jobName, CancellationToken cancellationToken = default);
}
