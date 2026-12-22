using System.IO.Compression;
using System.Text;
using Platform.Application.Export;
using Platform.Application.Import;

namespace Platform.Infrastructure.Tests.Import;

/// <summary>MISS-16a: reading other people's spreadsheets - workbooks as Excel writes them, CSV files with either separator and Arabic text, and files that must be refused.</summary>
public sealed class TableFileReaderTests
{
    private static string[][] Cells(byte[] content)
    {
        var read = TableFileReader.Read(content);
        Assert.True(read.IsSuccess, read.IsFailure ? read.Error.Code : string.Empty);
        return read.Value.Rows.Select(r => r.Cells.ToArray()).ToArray();
    }

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    /// <summary>A workbook made of the given parts, the way Excel lays it out.</summary>
    private static byte[] Workbook(string sheets, string relations, params (string Path, string Xml)[] parts)
    {
        const string main = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, string xml)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open());
                writer.Write(xml);
            }

            Add("xl/workbook.xml", $"<workbook {main}><sheets>{sheets}</sheets></workbook>");
            Add("xl/_rels/workbook.xml.rels", $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">{relations}</Relationships>");
            foreach (var (path, xml) in parts) Add(path, xml.Replace("MAIN", main, StringComparison.Ordinal));
        }

        return memory.ToArray();
    }

    private static byte[] OneSheet(string rows, string? shared = null)
    {
        var parts = new List<(string, string)> { ("xl/worksheets/sheet1.xml", $"<worksheet MAIN><sheetData>{rows}</sheetData></worksheet>") };
        if (shared is not null) parts.Add(("xl/sharedStrings.xml", $"<sst MAIN>{shared}</sst>"));
        return Workbook("<sheet name=\"A\" sheetId=\"1\" r:id=\"rId1\"/>", "<Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\"/>", [.. parts]);
    }

    [Fact]
    public void Our_own_workbooks_are_read_back()
    {
        var book = new XlsxWorkbook();
        var sheet = book.AddSheet("Products", ["Name", "Price"]);
        book.AddRow(sheet, "عصير <تفاح> & more", 12.5m);
        book.AddRow(sheet, null, new XlsxWorkbook.Money(3m));

        Assert.Equal([["Name", "Price"], ["عصير <تفاح> & more", "12.5"], ["", "3"]], Cells(book.ToBytes()));
    }

    [Fact]
    public void Shared_rich_and_formula_texts_gaps_and_stored_numbers_are_read_as_shown()
    {
        var file = OneSheet(
            "<row r=\"2\"><c r=\"A2\" t=\"s\"><v>0</v></c><c r=\"C2\" t=\"s\"><v>1</v></c></row><row r=\"3\"/>"
            + "<row r=\"5\"><c r=\"A5\"><v>1.1000000000000001</v></c><c r=\"B5\"><v>6291000000075</v></c><c r=\"C5\"><v>6.291000000075E12</v></c>"
            + "<c r=\"D5\" t=\"str\"><f>A1&amp;B1</f><v>joined</v></c><c r=\"E5\" t=\"e\"><v>#N/A</v></c><c r=\"F5\" s=\"3\"/></row>",
            "<si><t>Name</t></si><si><r><t>Selling </t></r><r><t>price</t></r><rPh sb=\"0\" eb=\"1\"><t>aid</t></rPh></si>");

        var rows = TableFileReader.Read(file).Value.Rows;
        Assert.Equal([2, 5], rows.Select(r => r.Number));   // the rows of the file, for "row 5 is wrong"
        Assert.Equal(["Name", "", "Selling price"], rows[0].Cells);
        Assert.Equal(["1.1", "6291000000075", "6291000000075", "joined", "#N/A"], rows[1].Cells);
        Assert.Equal(string.Empty, rows[1].Cell(40));
    }

    [Fact]
    public void The_first_visible_sheet_is_read()
    {
        var file = Workbook("<sheet name=\"Lists\" sheetId=\"1\" state=\"hidden\" r:id=\"rId1\"/><sheet name=\"B\" sheetId=\"2\" r:id=\"rId2\"/>",
            "<Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\"/><Relationship Id=\"rId2\" Target=\"/xl/worksheets/sheet2.xml\"/>",
            ("xl/worksheets/sheet1.xml", "<worksheet MAIN><sheetData><row><c><v>1</v></c></row></sheetData></worksheet>"),
            ("xl/worksheets/sheet2.xml", "<worksheet MAIN><sheetData><row><c><v>2</v></c></row></sheetData></worksheet>"));
        Assert.Equal([["2"]], Cells(file));
    }

    [Theory]
    [InlineData("Name,Price\r\n\"Cola, 1L\",12.5\r\n\r\n\"5\"\" pipe\nlong\",3")]
    [InlineData("Name;Price\n\"Cola, 1L\";12.5\n\n\"5\"\" pipe\nlong\";3\n")]
    [InlineData("sep=|\nName|Price\n\"Cola, 1L\"|12.5\n\n\"5\"\" pipe\nlong\"|3")]
    [InlineData("Name\tPrice\rCola, 1L\t12.5\r\r\"5\"\" pipe\nlong\"\t3")]
    public void Csv_with_any_usual_separator_quotes_and_line_ends(string text)
        => Assert.Equal([["Name", "Price"], ["Cola, 1L", "12.5"], ["5\" pipe\nlong", "3"]], Cells(Utf8(text)));

    [Fact]
    public void Csv_with_decimal_commas_is_split_at_the_semicolons()
        => Assert.Equal([["Name", "Price", "Cost"], ["Tea", "1,5", "1,2"], ["Milk", "2,5", "2,1"]], Cells(Utf8("Name;Price;Cost\nTea;1,5;1,2\nMilk;2,5;2,1")));

    [Fact]
    public void Arabic_csv_is_read_in_utf8_utf16_and_the_arabic_windows_code_page()
    {
        const string text = "الاسم,السعر\nشاي,5";
        string[][] expected = [["الاسم", "السعر"], ["شاي", "5"]];
        Assert.Equal(expected, Cells(Utf8(text)));
        Assert.Equal(expected, Cells([.. Encoding.UTF8.GetPreamble(), .. Utf8(text)]));
        Assert.Equal(expected, Cells([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text)]));
        Assert.Equal(expected, Cells(CodePagesEncodingProvider.Instance.GetEncoding(1256)!.GetBytes(text)));
    }

    [Fact]
    public void Files_that_cannot_be_used_are_refused_with_the_reason()
    {
        static string Code(byte[] content) => TableFileReader.Read(content).Error.Code;
        Assert.Equal("Platform.Import.Empty", Code([]));
        Assert.Equal("Platform.Import.Empty", Code(Utf8("\r\n , \r\n")));
        Assert.Equal("Platform.Import.TooLarge", Code(new byte[TableFileReader.MaxBytes + 1]));
        Assert.Equal("Platform.Import.OldOrProtected", Code([0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1]));
        Assert.Equal("Platform.Import.NotReadable", Code([.. "PK"u8, 3, 4, 9, 9, 9]));
        Assert.Equal("Platform.Import.NotReadable", Code([0x89, 0x50, 0x4E, 0x47, 0, 0, 0, 1]));   // a picture
        Assert.Equal("Platform.Import.NotReadable", Code(OneSheet("<row><c><v>1</v></row>")));   // broken inside
        Assert.Equal("Platform.Import.TooManyRows", Code(Utf8(string.Concat(Enumerable.Repeat("a,1\n", TableFileReader.MaxRows + 1)))));
    }

    [Fact]
    public void A_workbook_cannot_pull_in_anything_from_outside()
    {
        var file = Workbook("<sheet name=\"A\" sheetId=\"1\" r:id=\"rId1\"/>", "<Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\"/>",
            ("xl/worksheets/sheet1.xml", "<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///c:/windows/win.ini\">]><worksheet MAIN><sheetData><row><c t=\"str\"><v>&e;</v></c></row></sheetData></worksheet>"));
        Assert.Equal("Platform.Import.NotReadable", TableFileReader.Read(file).Error.Code);
    }
}
