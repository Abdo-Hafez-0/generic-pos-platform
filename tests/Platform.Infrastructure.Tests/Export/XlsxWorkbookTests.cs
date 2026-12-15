using System.IO.Compression;
using System.Xml.Linq;
using Platform.Application.Export;

namespace Platform.Infrastructure.Tests.Export;

/// <summary>MISS-13d: our own small .xlsx writer - the package parts, the cells and their styles, as Excel reads them.</summary>
public sealed class XlsxWorkbookTests
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    private static Dictionary<string, XDocument> Parts(byte[] bytes)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        return zip.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var s = e.Open();
            return XDocument.Load(s);
        });
    }

    [Fact]
    public void A_workbook_has_the_package_parts_and_one_part_per_sheet_with_unique_names()
    {
        var book = new XlsxWorkbook();
        book.AddSheet("Sales by day", ["Day"]);
        book.AddSheet("Sales by day", ["Day"]);
        book.AddSheet("Bad/name:with*chars and far too long for excel", []);

        var parts = Parts(book.ToBytes());

        Assert.Contains("[Content_Types].xml", parts.Keys);
        Assert.Contains("_rels/.rels", parts.Keys);
        Assert.Contains("xl/workbook.xml", parts.Keys);
        Assert.Contains("xl/styles.xml", parts.Keys);
        Assert.Equal(["xl/worksheets/sheet1.xml", "xl/worksheets/sheet2.xml", "xl/worksheets/sheet3.xml"], parts.Keys.Where(k => k.StartsWith("xl/worksheets/")).Order());
        var names = parts["xl/workbook.xml"].Descendants(Main + "sheet").Select(s => (string)s.Attribute("name")!).ToList();
        Assert.Equal(["Sales by day", "Sales by day 2", "Badnamewithchars and far too lo"], names);
        Assert.All(names, n => Assert.True(n.Length <= 31));
    }

    [Fact]
    public void Cells_are_text_numbers_money_and_days_and_the_header_is_bold_and_frozen()
    {
        var book = new XlsxWorkbook();
        var sheet = book.AddSheet("S", ["Day", "Count", "Amount", "Note"], rightToLeft: true);
        book.AddRow(sheet, new DateOnly(2026, 12, 15), 3, new XlsxWorkbook.Money(1234.5m), "Rent & <water> \"x\"");
        book.AddRow(sheet, null, null, 7.25m, "إيجار");

        var xml = Parts(book.ToBytes())["xl/worksheets/sheet1.xml"];
        var cells = xml.Descendants(Main + "c").ToDictionary(c => (string)c.Attribute("r")!);

        Assert.Equal("1", (string)cells["A1"].Attribute("s")!);                     // bold header
        Assert.Equal("Day", cells["A1"].Value);
        Assert.Equal((XlsxWorkbook.Serial(new DateOnly(2026, 12, 15))).ToString(), cells["A2"].Element(Main + "v")!.Value);
        Assert.Equal(46371, XlsxWorkbook.Serial(new DateOnly(2026, 12, 15)));        // what Excel shows as 2026-12-15
        Assert.Equal("3", (string)cells["A2"].Attribute("s")!);                     // a day
        Assert.Equal(("3", "4"), (cells["B2"].Element(Main + "v")!.Value, (string)cells["B2"].Attribute("s")!));
        Assert.Equal(("1234.5", "2"), (cells["C2"].Element(Main + "v")!.Value, (string)cells["C2"].Attribute("s")!));   // money: #,##0.00
        Assert.Equal("Rent & <water> \"x\"", cells["D2"].Value);                    // escaped in the file, read back as written
        Assert.False(cells.ContainsKey("A3"));                                       // empty cells are left out
        Assert.Equal("7.25", cells["C3"].Element(Main + "v")!.Value);
        Assert.Equal("إيجار", cells["D3"].Value);
        var view = xml.Descendants(Main + "sheetView").Single();
        Assert.Equal("1", (string)view.Attribute("rightToLeft")!);
        Assert.Equal("frozen", (string)view.Element(Main + "pane")!.Attribute("state")!);
    }

    [Theory]
    [InlineData(0, "A")]
    [InlineData(25, "Z")]
    [InlineData(26, "AA")]
    [InlineData(701, "ZZ")]
    [InlineData(702, "AAA")]
    public void Columns_are_named_as_in_excel(int index, string name) => Assert.Equal(name, XlsxWorkbook.ColumnName(index));
}
