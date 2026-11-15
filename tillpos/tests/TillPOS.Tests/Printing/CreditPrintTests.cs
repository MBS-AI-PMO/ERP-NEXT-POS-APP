using TillPOS.Core.Sales;
using TillPOS.Core.Shifts;
using TillPOS.Printing;

namespace TillPOS.Tests.Printing;

/// <summary>Credit bills on paper: NOT PAID, the amount on account, a signature for the customer; the reports list credit per
/// customer.</summary>
public class CreditPrintTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 15, 9, 30, 0, TimeSpan.FromHours(4));
    private static readonly ReceiptHeader Header = new("AL AIN MARKETING L.L.C", "Nuaimiya 1, Ajman", "100393406200003", "Till 1", null);

    private static Receipt Bill(decimal total, ReceiptKind kind = ReceiptKind.Sale) =>
        new(kind == ReceiptKind.Sale ? "TILL1-20261115093000-000001" : "TILL1-20261115100000-000002", kind,
            kind == ReceiptKind.Sale ? null : "TILL1-20261115093000-000001", "S1", "sajjad", At,
            [new ReceiptLine(1, "RICE5", "BASMATI RICE 5KG", null, "Nos", 1m, kind == ReceiptKind.Sale ? 1m : -1m, Math.Abs(total), Math.Abs(total), total, null, null, false, null)],
            total, Math.Round(total / 1.05m, 2), total - Math.Round(total / 1.05m, 2), total, false, 0m, 0m, [], 0m, 0m, null)
        {
            IsCredit = true,
            Customer = "AL AIN HOTEL 4STAR",
            CustomerName = "AL AIN HOTEL 4STAR",
            CashierName = "Sajjad Ali",
        };

    [Theory]
    [InlineData(PaperWidth.Mm80)]
    [InlineData(PaperWidth.Mm58)]
    public void A_credit_sale_prints_not_paid_on_account_and_a_signature_line(PaperWidth paper)
    {
        var lines = ReceiptRenderer.Layout(Bill(261.61m), Header, paper);
        var text = lines.Select(l => l.Text.Trim()).ToList();

        Assert.Contains("*** CREDIT SALE - NOT PAID ***", text);
        Assert.Contains(text, t => t.StartsWith("On account (credit)") && t.EndsWith("261.61"));
        Assert.Contains("Customer signature:", text);
        Assert.Contains(text, t => t.StartsWith("Customer") && t.Contains("AL AIN HOTEL 4STAR"));
        Assert.DoesNotContain(text, t => t.StartsWith("Cash ") || t.StartsWith("Change") || t.StartsWith("Rounding"));
        Assert.All(lines.Where(l => l.Style is LineStyle.Normal or LineStyle.Bold or LineStyle.Big), l => Assert.True(l.Text.Length <= (int)paper, l.Text));
    }

    [Fact]
    public void A_credit_return_prints_credited_to_account_and_no_signature()
    {
        var text = ReceiptRenderer.Layout(Bill(-50m, ReceiptKind.Return), Header, PaperWidth.Mm80).Select(l => l.Text.Trim()).ToList();

        Assert.Contains("*** CREDITED TO ACCOUNT ***", text);
        Assert.Contains(text, t => t.StartsWith("Credited to account") && t.EndsWith("-50.00"));
        Assert.DoesNotContain("Customer signature:", text);
        Assert.DoesNotContain(text, t => t.StartsWith("Refund paid"));
    }

    [Fact]
    public void The_day_end_lists_credit_sales_per_customer()
    {
        var details = new ShiftReportDetails(null, null, 2, 0, 400m, 0m, 400m, 0m, 0m, 400m, 19.05m, 380.95m,
            [new NamedAmount("Cash Counter 1", 100m), new NamedAmount(ShiftReport.CreditPayment, 300m, 1)], [new NamedAmount("FOOD", 400m)],
            [new CashierSales("Sajjad Ali", 2, 400m, [new NamedAmount("Cash Counter 1", 100m), new NamedAmount(ShiftReport.CreditPayment, 300m, 1)])],
            new ShiftActivity(0, 0, 0, 0, 0m, 0, 0m, 0, 0))
        {
            CreditCustomers = [new NamedAmount("AL AIN HOTEL 4STAR", 300m, 1)],
        };
        var data = new DayEndReportData(At, At.AddHours(8),
            [new DayEndShift("S1", "Sajjad Ali", "Sajjad Ali", "Counter 1", At, At.AddHours(8), [new ShiftModeSummary("Cash Counter 1", 100m, 200m, 200m, 0m)])],
            details, 0, 0m, 0, 0m);

        var text = ShiftReportRenderer.DayEndLayout(data, Header, "Sup", At.AddHours(8), PaperWidth.Mm80).Select(l => l.Text.Trim()).ToList();

        Assert.Contains(text, t => t.StartsWith("Credit (on account)") && t.EndsWith("300.00"));
        Assert.Contains("CREDIT SALES (ON ACCOUNT)", text);
        Assert.Contains(text, t => t.StartsWith("AL AIN HOTEL 4STAR (1)") && t.EndsWith("300.00"));
    }
}
