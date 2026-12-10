using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using Client.Desktop.Printing;
using CustomerAccounts.Application.Printing;
using CustomerAccounts.Application.Queries;
using CustomerAccounts.Contracts.Models;
using CustomerAccounts.UI.Resources;
using CustomerAccounts.UI.ViewModels;
using Platform.Presentation.Printing;

namespace UI.Tests.Accounts;

/// <summary>
/// MISS-12d (owner's choices 2026-12-10): the full statement as an A4 document in the language the app shows (the shop's lines, the customer,
/// the period, the entries, the balances, page numbers in that language), and the desktop's layout of any printable document (one column,
/// right to left for Arabic, amounts at the end of their column, a bold total row).
/// </summary>
public sealed class StatementPrintingTests
{
    private static readonly Guid Sara = Guid.NewGuid();

    private static AccountRow Row(decimal balance = 70m, decimal overdue = 0m, DateTime? dueSince = null)
        => new(new AccountRowResult(Sara, "C001", "Sara Ahmed", true,
            new CustomerAccountResult(Sara, true, 600m, 30, balance, 530m, 0m, overdue, null, dueSince)));

    private static AccountStatementResult Statement() => new(Sara, new DateTime(2026, 11, 1), new DateTime(2026, 12, 11), 0m,
    [
        new(Guid.NewGuid(), new DateTime(2026, 11, 5, 10, 0, 0, DateTimeKind.Utc), AccountEntryKindContract.Opening, 120m, 120m, null, null, null, "from the notebook", "owner"),
        new(Guid.NewGuid(), new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc), AccountEntryKindContract.Payment, -50m, 70m, "payment", Guid.NewGuid(), null, null, "owner"),
    ], 70m);

    private static T InCulture<T>(string name, Func<T> work)
    {
        var (culture, ui) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(name);
        try { return work(); }
        finally { (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, ui); }
    }

    private static PrintableDocument Pages(string culture, AccountRow? row = null) => InCulture(culture, () =>
        CustomerAccountsViewModel.StatementPages(Statement(), row ?? Row(), new StatementPrintOptions { StoreName = "Corner Shop", HeaderLines = ["12 Main Street"] },
            "Shop Owner", new DateTime(2026, 11, 1), new DateTime(2026, 12, 10), new DateTime(2026, 12, 10, 14, 30, 0)));

    [Fact]
    public void The_A4_statement_has_the_shops_lines_the_customer_every_entry_and_the_closing_balance_in_bold()
    {
        var document = Pages("en-US");

        Assert.Equal(["Corner Shop", "12 Main Street"], document.HeaderLines);
        Assert.Equal("Statement - C001 Sara Ahmed", document.Title);
        Assert.False(document.RightToLeft);
        Assert.Equal("Page {0} of {1}", document.PageNumberFormat);
        var about = Assert.IsType<PrintableFields>(document.Blocks[0]).Fields;
        Assert.Contains(about, f => f.Label == "Customer" && f.Value == "C001 Sara Ahmed" && f.Strong);
        Assert.Contains(about, f => f.Label == "Printed" && f.Value.EndsWith("by Shop Owner", StringComparison.Ordinal));
        var table = Assert.IsType<PrintableTable>(document.Blocks[2]);
        Assert.Equal(["When", "What", "Charged", "Paid", "Balance", "Note"], table.Columns.Select(c => c.Header));
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal(("Opening balance", "120.00", "from the notebook"), (table.Rows[0][1], table.Rows[0][2], table.Rows[0][5]));
        Assert.Equal(("50.00", "70.00"), (table.Rows[1][3], table.Rows[1][4]));
        Assert.Equal(("Balance at the end", "70.00"), (table.TotalRow![1], table.TotalRow[4]));
    }

    [Fact]
    public void In_Arabic_the_A4_statement_reads_right_to_left_with_its_own_words_and_says_what_is_overdue()
    {
        var document = Pages("ar-EG", Row(overdue: 70m, dueSince: new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc)));

        Assert.True(document.RightToLeft);
        Assert.Equal("صفحة {0} من {1}", document.PageNumberFormat);
        Assert.StartsWith("كشف حساب", document.Title);
        Assert.Contains(Assert.IsType<PrintableFields>(document.Blocks[^1]).Fields, f => f.Label == "متأخر" && f.Strong);
    }

    [Fact]
    public void The_desktop_lays_a_document_out_on_A4_in_one_column_right_to_left_when_asked_with_a_bold_total_row()
    {
        var document = Pages("ar-EG");

        var (pageWidth, columns, direction, tables, lastRowBold, numberAlignment) = WpfThread.Run(() =>
        {
            var flow = FlowDocumentBuilder.Build(document);
            var table = flow.Blocks.OfType<Table>().Last();
            var last = table.RowGroups[^1].Rows[^1];
            var firstNumber = (Paragraph)table.RowGroups[^1].Rows[0].Cells[2].Blocks.FirstBlock;
            return (flow.PageWidth, flow.ColumnWidth, flow.FlowDirection, flow.Blocks.OfType<Table>().Count(),
                ((Paragraph)last.Cells[1].Blocks.FirstBlock).FontWeight == FontWeights.Bold, firstNumber.TextAlignment);
        });

        Assert.Equal(FlowDocumentBuilder.A4.Width, pageWidth);
        Assert.Equal(pageWidth, columns);                 // one column across the page
        Assert.Equal(FlowDirection.RightToLeft, direction);
        Assert.Equal(3, tables);                          // the details, the balance at the start, the entries (nothing overdue)
        Assert.True(lastRowBold);
        Assert.Equal(TextAlignment.Right, numberAlignment);
    }
}
