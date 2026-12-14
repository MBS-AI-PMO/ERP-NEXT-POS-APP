using ClosedXML.Excel;
using TillPOS.Core.Reports;
using TillPOS.Printing;

namespace TillPOS.Tests.Printing;

public class ReportExportTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "tillpos-export-" + Guid.NewGuid().ToString("N"), "sub");
    private static readonly ReceiptHeader Header = new("AL AIN MARKETING L.L.C", "Nuaimiya 1, Ajman", "100393406200003", "Till 1", null);
    private static readonly ReportFilter Filter = new(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), "Sajjad Ali", null, PaymentFilter.Cash, ReportGrouping.Day);

    public void Dispose()
    {
        var root = Path.GetDirectoryName(_folder)!;
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    private static ReportExport Export() => new("TILL2", "All reports", Filter,
    [
        ("Summary", ["Period", "Bills", "Sales"], [["2026-11-01", 3, 1234.5m], ["2026-11-02", 0, null]]),
        ("Sales: by/type?", ["Type", "Amount"], [["Counter", 10.25m]]),
    ]);

    [Fact]
    public void Saves_xlsx_with_one_sheet_per_report_and_numbers_as_numbers()
    {
        var path = new ReportExcel().Save(Export(), _folder);

        Assert.Equal(Path.Combine(_folder, "TILL2 All reports 2026-11-01 to 2026-11-30.xlsx"), path);
        using var book = new XLWorkbook(path);
        Assert.Equal(["Summary", "Sales by type"], book.Worksheets.Select(s => s.Name).ToArray());
        var sheet = book.Worksheet("Summary");
        Assert.Contains("TILL2", sheet.Cell("A1").GetString());
        Assert.Contains("All reports", sheet.Cell("A1").GetString());
        var header = sheet.CellsUsed(c => c.GetString() == "Bills").Single();
        var bills = sheet.Cell(header.Address.RowNumber + 1, header.Address.ColumnNumber);
        Assert.Equal(XLDataType.Number, bills.DataType);
        Assert.Equal(3, bills.GetDouble());
        var sales = sheet.Cell(header.Address.RowNumber + 1, header.Address.ColumnNumber + 1);
        Assert.Equal(XLDataType.Number, sales.DataType);
        Assert.Equal(1234.5, sales.GetDouble());
        Assert.Equal("#,##0.00", sales.Style.NumberFormat.Format);
    }

    [Fact]
    public void A_second_export_does_not_overwrite()
    {
        var exporter = new ReportExcel();
        var first = exporter.Save(Export(), _folder);
        var second = exporter.Save(Export(), _folder);
        var third = exporter.Save(Export(), _folder);

        Assert.EndsWith("2026-11-30.xlsx", first);
        Assert.EndsWith("2026-11-30 (2).xlsx", second);
        Assert.EndsWith("2026-11-30 (3).xlsx", third);
        Assert.True(File.Exists(first) && File.Exists(second) && File.Exists(third));
    }

    [Theory]
    [InlineData(PaperWidth.Mm80)]
    [InlineData(PaperWidth.Mm58)]
    public void Summary_print_fits_both_paper_widths(PaperWidth paper)
    {
        var summary = new ReportSummary(1234, 12, 1234567.891m, 1000.5m, 1233567.39m, -2345.67m, -0.41m, 1230000.31m, 58571.92m, 1171428.39m,
            new PaymentSplit(900000.5m, 300000m, 1000m, 2000m, 30000m));
        var filter = Filter with { Cashier = "A Very Long Cashier Name That Wraps", Counter = "Counter 1" };

        var lines = ReportSummaryRenderer.Layout("Sales summary - Month", filter, summary, 3, 456.75m, "Bibek Poudel", Header,
            new DateTimeOffset(2026, 12, 1, 9, 30, 0, TimeSpan.FromHours(4)), paper);

        Assert.NotEmpty(lines);
        foreach (var line in lines.Where(l => l.Style != LineStyle.Title)) Assert.True(line.Text.Length <= (int)paper, line.Text);
        var text = string.Join("\n", lines.Select(l => l.Text));
        Assert.Contains("Cash kept", text);
        Assert.Contains("Bibek Poudel", text);
        Assert.Contains("01/11/2026", text);
        Assert.Contains("1233567.39", text);
        Assert.Contains(lines, l => l.Text.StartsWith("Deliveries unpaid (3)", StringComparison.Ordinal) && l.Text.EndsWith("456.75", StringComparison.Ordinal));
    }

    [Fact]
    public void Sheet_notes_are_written_under_the_filters()
    {
        var export = Export() with { Notes = new Dictionary<string, IReadOnlyList<string>> { ["Summary"] = ["Item search: milk", "Department: Dairy"] } };

        var path = new ReportExcel().Save(export, _folder);

        using var book = new XLWorkbook(path);
        var summary = book.Worksheet("Summary");
        Assert.Equal("Item search: milk", summary.Cell(6, 1).GetString());
        Assert.Equal("Department: Dairy", summary.Cell(7, 1).GetString());
        Assert.Equal("Period", summary.Cell(9, 1).GetString());           // the table moves down below the notes
        Assert.Equal("Type", book.Worksheet("Sales by type").Cell(7, 1).GetString());   // a sheet without notes is as before
    }
}
