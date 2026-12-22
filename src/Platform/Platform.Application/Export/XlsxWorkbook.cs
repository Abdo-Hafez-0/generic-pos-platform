using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;

namespace Platform.Application.Export;

/// <summary>
/// MISS-13d (owner, 2026-12-12: one Excel workbook for the shop's accountant, written by our own small writer - no paid component): a minimal
/// Office Open XML spreadsheet (.xlsx) - sheets of rows whose cells are text, whole numbers, money (2 decimals) or days; the first row of each
/// sheet is its bold header, frozen. Opens in Excel, LibreOffice and Google Sheets. Nothing else (no formulas, no charts).
/// </summary>
public sealed class XlsxWorkbook
{
    /// <summary>A money amount: written as a number shown with 2 decimals and thousands separators.</summary>
    public readonly record struct Money(decimal Value);

    private readonly List<(string Name, IReadOnlyList<string> Header, List<IReadOnlyList<object?>> Rows, bool RightToLeft, IReadOnlyCollection<int> TextColumns)> _sheets = [];

    /// <summary>A new sheet (its name is cut to Excel's 31 characters and made unique); add rows with <see cref="AddRow"/>.</summary>
    /// <param name="textColumns">Columns Excel keeps exactly as typed (a barcode keeps its leading zeros) - MISS-16a, for a sheet to fill in.</param>
    public int AddSheet(string name, IReadOnlyList<string> header, bool rightToLeft = false, IReadOnlyCollection<int>? textColumns = null)
    {
        var clean = new string((name ?? "Sheet").Where(c => c is not ('[' or ']' or ':' or '*' or '?' or '/' or '\\')).ToArray()).Trim();
        if (clean.Length == 0) clean = "Sheet";
        if (clean.Length > 31) clean = clean[..31];
        var unique = clean;
        for (var n = 2; _sheets.Any(s => string.Equals(s.Name, unique, StringComparison.OrdinalIgnoreCase)); n++)
            unique = (clean.Length > 28 ? clean[..28] : clean) + " " + n.ToString(CultureInfo.InvariantCulture);
        _sheets.Add((unique, header, [], rightToLeft, textColumns ?? []));
        return _sheets.Count - 1;
    }

    /// <summary>A row of <paramref name="sheet"/>: each cell a string, int/long, decimal (a plain number), <see cref="Money"/>, DateOnly, DateTime (its day) or null (empty).</summary>
    public void AddRow(int sheet, params object?[] cells) => _sheets[sheet].Rows.Add(cells);

    public IReadOnlyList<string> SheetNames => _sheets.Select(s => s.Name).ToList();

    public byte[] ToBytes()
    {
        using var memory = new MemoryStream();
        Write(memory);
        return memory.ToArray();
    }

    public void Write(Stream output)
    {
        if (_sheets.Count == 0) AddSheet("Sheet", []);
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        Entry(zip, "[Content_Types].xml", ContentTypes());
        Entry(zip, "_rels/.rels",
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
            + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>"
            + "</Relationships>");
        Entry(zip, "xl/workbook.xml", WorkbookXml());
        Entry(zip, "xl/_rels/workbook.xml.rels", WorkbookRels());
        Entry(zip, "xl/styles.xml", StylesXml);
        for (var i = 0; i < _sheets.Count; i++) Entry(zip, $"xl/worksheets/sheet{i + 1}.xml", SheetXml(i));
    }

    // ---- the parts

    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    /// <summary>Styles: 0 plain, 1 bold (the header), 2 money "#,##0.00", 3 a day "yyyy-mm-dd", 4 a whole number, 5 text as typed.</summary>
    private const string StylesXml =
        "<styleSheet xmlns=\"" + Main + "\">"
        + "<numFmts count=\"1\"><numFmt numFmtId=\"164\" formatCode=\"yyyy-mm-dd\"/></numFmts>"
        + "<fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>"
        + "<fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills>"
        + "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>"
        + "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>"
        + "<cellXfs count=\"6\">"
        + "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>"
        + "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/>"
        + "<xf numFmtId=\"4\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>"
        + "<xf numFmtId=\"164\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>"
        + "<xf numFmtId=\"1\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>"
        + "<xf numFmtId=\"49\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>"
        + "</cellXfs>"
        + "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles>"
        + "</styleSheet>";

    private string ContentTypes()
    {
        var sb = new StringBuilder("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
        sb.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
        sb.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
        sb.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
        sb.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
        for (var i = 1; i <= _sheets.Count; i++)
            sb.Append($"<Override PartName=\"/xl/worksheets/sheet{i}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
        return sb.Append("</Types>").ToString();
    }

    private string WorkbookXml()
    {
        var sb = new StringBuilder($"<workbook xmlns=\"{Main}\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>");
        for (var i = 0; i < _sheets.Count; i++) sb.Append($"<sheet name=\"{Escape(_sheets[i].Name)}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>");
        return sb.Append("</sheets></workbook>").ToString();
    }

    private string WorkbookRels()
    {
        var sb = new StringBuilder("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
        for (var i = 0; i < _sheets.Count; i++)
            sb.Append($"<Relationship Id=\"rId{i + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{i + 1}.xml\"/>");
        sb.Append($"<Relationship Id=\"rId{_sheets.Count + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
        return sb.Append("</Relationships>").ToString();
    }

    private string SheetXml(int index)
    {
        var (_, header, rows, rtl, textColumns) = _sheets[index];
        var columns = Math.Max(header.Count, rows.Count == 0 ? 0 : rows.Max(r => r.Count));
        var sb = new StringBuilder($"<worksheet xmlns=\"{Main}\">");
        sb.Append("<sheetViews><sheetView workbookViewId=\"0\"").Append(rtl ? " rightToLeft=\"1\"" : string.Empty).Append('>');
        if (header.Count > 0) sb.Append("<pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/>");
        sb.Append("</sheetView></sheetViews>");
        if (columns > 0)
        {
            sb.Append("<cols>");
            for (var c = 0; c < columns; c++)
            {
                var widest = Math.Max(c < header.Count ? header[c].Length : 0, rows.Select(r => c < r.Count ? Shown(r[c]).Length : 0).DefaultIfEmpty(0).Max());
                var width = Math.Clamp(widest + 2, 8, 60);
                sb.Append($"<col min=\"{c + 1}\" max=\"{c + 1}\" width=\"{width}\"{(textColumns.Contains(c) ? " style=\"5\"" : string.Empty)} customWidth=\"1\"/>");
            }

            sb.Append("</cols>");
        }

        sb.Append("<sheetData>");
        var rowNumber = 0;
        if (header.Count > 0)
        {
            rowNumber++;
            sb.Append($"<row r=\"{rowNumber}\">");
            for (var c = 0; c < header.Count; c++) sb.Append(Cell(c, rowNumber, header[c], bold: true));
            sb.Append("</row>");
        }

        foreach (var row in rows)
        {
            rowNumber++;
            sb.Append($"<row r=\"{rowNumber}\">");
            for (var c = 0; c < row.Count; c++) sb.Append(Cell(c, rowNumber, row[c], bold: false, asTyped: textColumns.Contains(c)));
            sb.Append("</row>");
        }

        return sb.Append("</sheetData></worksheet>").ToString();
    }

    private static string Cell(int column, int row, object? value, bool bold, bool asTyped = false)
    {
        var at = ColumnName(column) + row.ToString(CultureInfo.InvariantCulture);
        string Number(decimal n, int style) => $"<c r=\"{at}\" s=\"{style}\"><v>{n.ToString("0.############################", CultureInfo.InvariantCulture)}</v></c>";   // no trailing zeros
        return value switch
        {
            null => string.Empty,
            Money m => Number(m.Value, 2),
            decimal d => Number(d, 0),
            int i => Number(i, 4),
            long l => Number(l, 4),
            DateOnly day => Number(Serial(day), 3),
            DateTime time => Number(Serial(DateOnly.FromDateTime(time)), 3),
            _ => $"<c r=\"{at}\" t=\"inlineStr\"{(bold ? " s=\"1\"" : asTyped ? " s=\"5\"" : string.Empty)}><is><t xml:space=\"preserve\">{Escape(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty)}</t></is></c>",
        };
    }

    /// <summary>Excel's day number (1900 date system: 1900-03-01 is 61; every day the tests and shops use is after it).</summary>
    public static int Serial(DateOnly day) => day.DayNumber - new DateOnly(1899, 12, 30).DayNumber;

    /// <summary>A, B, ..., Z, AA, AB...</summary>
    public static string ColumnName(int index)
    {
        var name = string.Empty;
        for (var n = index + 1; n > 0; n = (n - 1) / 26) name = (char)('A' + (n - 1) % 26) + name;
        return name;
    }

    private static string Shown(object? value) => value switch
    {
        null => string.Empty,
        Money m => m.Value.ToString("#,##0.00", CultureInfo.InvariantCulture),
        DateOnly or DateTime => "yyyy-mm-dd",
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
    };

    private static string Escape(string text)
    {
        // characters XML 1.0 cannot carry are dropped
        var clean = new string(text.Where(c => c is '\t' or '\n' or '\r' || c >= ' ').ToArray());
        return SecurityElement.Escape(clean) ?? string.Empty;
    }

    private static void Entry(ZipArchive zip, string path, string xml)
    {
        var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
        using var stream = entry.Open();
        var bytes = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" + xml);
        stream.Write(bytes, 0, bytes.Length);
    }
}
