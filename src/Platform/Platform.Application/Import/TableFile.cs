namespace Platform.Application.Import;

/// <summary>One row of a table file as text; <see cref="Number"/> is its row in the file (1 = the first), so a person can find it again.</summary>
public sealed record TableRow(int Number, IReadOnlyList<string> Cells)
{
    /// <summary>The trimmed text of a column (0 = the first); empty when the row is shorter.</summary>
    public string Cell(int column) => column >= 0 && column < Cells.Count ? Cells[column].Trim() : string.Empty;
}

/// <summary>
/// MISS-16a: what a spreadsheet file holds, as plain text - the first visible sheet of a workbook, or a CSV file. Rows with nothing in them are
/// left out. Numbers of a workbook are written with a dot and no thousands separators, whatever the computer's language.
/// </summary>
public sealed record TableFile(IReadOnlyList<TableRow> Rows);
