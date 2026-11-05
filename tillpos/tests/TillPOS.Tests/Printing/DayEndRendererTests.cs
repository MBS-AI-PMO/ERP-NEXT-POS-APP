using TillPOS.Core.Shifts;
using TillPOS.Printing;

namespace TillPOS.Tests.Printing;

public class DayEndRendererTests
{
    private static readonly TimeSpan Gulf = TimeSpan.FromHours(4);
    private static readonly DateTimeOffset At = new(2026, 11, 3, 6, 2, 0, Gulf);
    private static readonly ReceiptHeader Header = new("AL AIN MARKETING L.L.C", "Nuaimiya 1, Ajman", "100393406200003", "Till 1", null);

    private static DayEndReportData Data() => new(At, At.AddHours(16),
        [
            new DayEndShift("S1", "Sajjad Ali", "Sajjad Ali", "Counter 1", At, At.AddHours(8),
                [new ShiftModeSummary("Cash Counter 1", 1500m, 2889.50m, 2885m, -4.50m), new ShiftModeSummary("Credit Card", 0m, 900.68m, 900.68m, 0m)]),
            new DayEndShift("S2", "Bibek Poudel", "Night Supervisor", "Counter 1", At.AddHours(8), At.AddHours(16),
                [new ShiftModeSummary("Cash Counter 1", 1500m, 2300m, 2301m, 1m), new ShiftModeSummary("Credit Card", 0m, 200m, 200m, 0m)]),
        ],
        new ShiftReportDetails("TILL1-20261103064245-017173", "TILL1-20261103220000-017400", 200, 1, 3700m, 10m, 3690m, -5m, -0.41m, 3684.59m, 175.46m, 3509.13m,
            [new NamedAmount("Cash Counter 1", 2689.50m), new NamedAmount("Credit Card", 1100.68m)],
            [new NamedAmount("FRESH ITEMS", 2000m), new NamedAmount("BAKERY", 1684.59m)],
            [
                new CashierSales("Sajjad Ali", 146, 2290.18m, [new NamedAmount("Cash Counter 1", 1389.50m), new NamedAmount("Credit Card", 900.68m)]),
                new CashierSales("Bibek Poudel", 55, 1394.41m, [new NamedAmount("Cash Counter 1", 1300m), new NamedAmount("Credit Card", 200m)]),
            ],
            new ShiftActivity(11, 11, 0, 12, 96.32m, 0, 0m, 0, 0, Reprints: 4)),
        5, 192.09m, 2, 45m);

    [Theory]
    [InlineData(PaperWidth.Mm80)]
    [InlineData(PaperWidth.Mm58)]
    public void Every_line_fits_the_paper(PaperWidth paper)
    {
        var lines = ShiftReportRenderer.DayEndLayout(Data(), Header, "Bibek Poudel", At.AddHours(16), paper);

        foreach (var line in lines.Where(l => l.Style != LineStyle.Title)) Assert.True(line.Text.Length <= (int)paper, line.Text);
    }

    [Fact]
    public void It_lists_every_cashier_and_shift_then_the_day_totals_in_order()
    {
        var lines = ShiftReportRenderer.DayEndLayout(Data(), Header, "Bibek Poudel", At.AddHours(16), PaperWidth.Mm80);
        var text = string.Join("\n", lines.Select(l => l.Text));

        Assert.Contains(new PrintLine("DAY END (Z)", LineStyle.Title), lines);
        var order = new[] { "DAY END (Z)", "Till 1", "DAY DETAILS", "03/11/2026 06:02", "03/11/2026 22:02", "SHIFTS", "SAJJAD ALI", "BIBEK POUDEL", "Total difference",
            "SALES DETAILS", "NET SALES", "PAYMENT DETAILS", "DEPARTMENT-WISE SALES", "CASHIER-WISE SALES", "Sajjad Ali (146)", "Bibek Poudel (55)",
            "PAYMENTS BY CASHIER", "HOLDS AND VOIDS", "Bills reprinted", "Deliveries paid (5)", "Deliveries still out (2)", "Day End by supervisor: Bibek Poudel", "Signature" };
        var at = -1;
        foreach (var part in order)
        {
            var next = text.IndexOf(part, at + 1, StringComparison.Ordinal);
            Assert.True(next > at, $"'{part}' is missing or out of order");
            at = next;
        }
    }

    [Fact]
    public void Each_shift_shows_its_own_count_and_the_differences_add_up()
    {
        var text = string.Join("\n", ShiftReportRenderer.DayEndLayout(Data(), Header, "Sup", At, PaperWidth.Mm80).Select(l => l.Text));

        Assert.Contains("2885.00", text);
        Assert.Contains("2301.00", text);
        Assert.Contains("-3.50", text);          // -4.50 + 1.00
        Assert.Contains("Night Supervisor", text); // closed by someone else than the cashier who worked it
    }

    [Fact]
    public void A_reprint_is_marked_copy_and_the_original_is_not()
    {
        Assert.DoesNotContain(ShiftReportRenderer.DayEndLayout(Data(), Header, "Sup", At, PaperWidth.Mm80), l => l.Text.Contains("COPY"));
        Assert.Contains(ShiftReportRenderer.DayEndLayout(Data(), Header, "Sup", At, PaperWidth.Mm80, copy: true), l => l.Text.Contains("*** COPY ***"));
    }

    [Fact]
    public void A_day_end_never_opens_the_drawer()
    {
        var bytes = ShiftReportRenderer.DayEndEscPosBytes(Data(), Header, "Sup", At, PaperWidth.Mm80);

        var kick = new byte[] { 0x1B, 0x70 };
        Assert.DoesNotContain(Enumerable.Range(0, bytes.Length - 1), i => bytes[i] == kick[0] && bytes[i + 1] == kick[1]);
    }
}
