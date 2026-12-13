using TillPOS.Core.Money;
using TillPOS.Core.Reports;
using TillPOS.Core.Sales;

namespace TillPOS.Tests.Core;

/// <summary>The Credit customers tab: credit sales and credit returns per customer, kept apart.</summary>
public class CreditCustomerReportTests
{
    private static readonly MoneySettings Money = new(2, RoundingMethod.Bankers, 0.25m);

    private static Receipt Bill(string id, decimal grand, string? customer, bool credit = true, ReceiptKind kind = ReceiptKind.Sale) =>
        new(id, kind, null, "S1", "simran", new DateTimeOffset(2026, 11, 15, 10, 0, 0, TimeSpan.FromHours(4)), [], grand, grand, 0m, grand,
            false, 0m, 0m, [], 0m, 0m, null)
        {
            IsCredit = credit,
            Customer = customer,
            CustomerName = customer,
        };

    [Fact]
    public void Credit_sales_and_credit_returns_are_kept_apart_per_customer()
    {
        var rows = CreditCustomerReport.Rows(
        [
            Bill("A1", 100m, "Hotel"),
            Bill("A2", 50.5m, "Hotel"),
            Bill("A3", -20m, "Hotel", kind: ReceiptKind.Return),
            Bill("B1", 300m, "Cafe"),
            Bill("C1", 999m, "Walk-in", credit: false),          // not on credit: ignored
        ], Money);

        Assert.Equal(
        [
            new CreditCustomerRow("Cafe", 1, 300m, 0m, 300m),
            new CreditCustomerRow("Hotel", 2, 150.5m, -20m, 130.5m),
        ], rows);
    }

    [Fact]
    public void A_customer_with_only_a_return_has_no_sales()
    {
        var row = Assert.Single(CreditCustomerReport.Rows([Bill("R1", -10m, "Hotel", kind: ReceiptKind.Return)], Money));
        Assert.Equal(new CreditCustomerRow("Hotel", 0, 0m, -10m, -10m), row);
    }
}
