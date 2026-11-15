using TillPOS.Core.Customers;
using TillPOS.Core.Money;
using TillPOS.Core.Payments;
using TillPOS.Core.Sales;
using TillPOS.Core.Security;
using TillPOS.Core.Shifts;
using TillPOS.Tests.Fakes;
using static TillPOS.Tests.TestUtil;

namespace TillPOS.Tests.Core;

/// <summary>Credit sales: the whole bill on the customer's account (a Sales Invoice in ERPNext), nothing taken at the till.</summary>
public class CreditSaleTests
{
    private static readonly MoneySettings Money = new(2, RoundingMethod.Bankers, 0.25m);
    private static readonly TillCustomer Hotel = new("AL AIN HOTEL 4STAR", "AL AIN HOTEL 4STAR", Group: "Commercial");

    private static Cart NewCart()
    {
        var catalog = new InMemoryCatalog();
        catalog.Items.Add(new TillPOS.Core.Catalog.Item("MILK", "Milk", "Dairy", null, "PCS", false, true));
        catalog.Prices.Add(new TillPOS.Core.Catalog.ItemPrice("P", "MILK", "PCS", M("6.79"), null, null));
        var cart = new Cart(new SaleContext(catalog, Money, "Standard Selling", "Stores", null, null, () => new DateOnly(2026, 11, 15)));
        cart.AddItem("MILK");
        cart.AddItem("MILK");
        return cart;
    }

    [Fact]
    public void A_credit_plan_is_the_exact_total_with_nothing_taken()
    {
        var plan = new PaymentCalculator(Money).Plan(M("13.58"), Tender.Credit());

        Assert.Equal(TenderKind.Credit, plan.Kind);
        Assert.Equal(M("13.58"), plan.AmountDue);
        Assert.False(plan.UsesErpRoundedTotal);
        Assert.Equal(0m, plan.CashTendered);
        Assert.Equal(0m, plan.CardAmount);
        Assert.Equal(0m, plan.RoundingDifference);
        Assert.True(plan.IsComplete);
    }

    [Fact]
    public void A_credit_refund_pays_nothing_back()
    {
        var plan = new PaymentCalculator(Money).PlanRefund(M("-6.79"), TenderKind.Credit);

        Assert.Equal(TenderKind.Credit, plan.Kind);
        Assert.Equal(M("-6.79"), plan.AmountDue);
        Assert.Equal(0m, plan.CashTendered);
    }

    [Fact]
    public void A_credit_sale_is_recorded_on_the_customer_with_no_payments()
    {
        var cart = NewCart();
        cart.Attach(Hotel);
        var plan = new PaymentCalculator(Money).Plan(cart.Totals().GrandTotal, Tender.Credit());

        var receipt = new SaleRecorder(new InMemoryReceiptStore(), 1, new TenderModes("Cash", "Card"), () => DateTimeOffset.Now).CompleteSale(cart, plan, "c", "S1");

        Assert.True(receipt.IsCredit);
        Assert.Empty(receipt.Payments);
        Assert.Equal("AL AIN HOTEL 4STAR", receipt.Customer);
        Assert.Equal(M("13.58"), receipt.GrandTotal);
        Assert.Equal(0m, receipt.Change);
    }

    [Fact]
    public void A_credit_sale_needs_a_customer()
    {
        var cart = NewCart();
        var plan = new PaymentCalculator(Money).Plan(cart.Totals().GrandTotal, Tender.Credit());

        var ex = Assert.Throws<InvalidOperationException>(() =>
            new SaleRecorder(new InMemoryReceiptStore(), 1, new TenderModes("Cash", "Card"), () => DateTimeOffset.Now).CompleteSale(cart, plan, "c", "S1"));
        Assert.Contains("customer", ex.Message);
    }

    [Fact]
    public void Returning_a_credit_sale_credits_the_account_and_pays_nothing()
    {
        var store = new InMemoryReceiptStore();
        var cart = NewCart();
        cart.Attach(Hotel);
        var sale = new SaleRecorder(store, 1, new TenderModes("Cash", "Card"), () => new DateTimeOffset(2026, 11, 15, 9, 0, 0, TimeSpan.FromHours(4)))
            .CompleteSale(cart, new PaymentCalculator(Money).Plan(cart.Totals().GrandTotal, Tender.Credit()), "c", "S1");
        var builder = new ReturnBuilder(store, cart.Context, 1, new TenderModes("Cash", "Card"), () => new DateTimeOffset(2026, 11, 15, 10, 0, 0, TimeSpan.FromHours(4)));

        var ret = builder.Build(sale, [new ReturnLineRequest(1, 1m)], TenderKind.Credit, "c", "S1", "sup");

        Assert.True(ret.IsCredit);
        Assert.Empty(ret.Payments);
        Assert.Equal("AL AIN HOTEL 4STAR", ret.Customer);
        Assert.Equal(M("-6.79"), ret.GrandTotal);
    }

    private static Receipt Bill(string id, decimal total, bool credit = false, string? customer = null, string cashier = "Sajjad", ReceiptKind kind = ReceiptKind.Sale) =>
        new(id, kind, null, "S1", cashier.ToLowerInvariant(), new DateTimeOffset(2026, 11, 15, 9, 0, 0, TimeSpan.FromHours(4)),
            [new ReceiptLine(1, "MILK", "Milk", null, "PCS", 1m, 1m, total, total, total, null, null, false, null)],
            total, Math.Round(total / 1.05m, 2), total - Math.Round(total / 1.05m, 2), total, false, 0m, 0m,
            credit ? [] : [new ReceiptPayment("Cash Counter 1", total)], 0m, 0m, null)
        {
            IsCredit = credit,
            Customer = customer,
            CustomerName = customer,
            CashierName = cashier,
        };

    private static readonly ShiftOpening Opening = new("S1", "sajjad", "Al Ain Counter 1", new DateTimeOffset(2026, 11, 15, 8, 0, 0, TimeSpan.FromHours(4)),
        [new ReceiptPayment("Cash Counter 1", 100m)]) { CashMode = "Cash Counter 1", CardMode = "Credit Card" };

    [Fact]
    public void Credit_sales_stay_out_of_the_drawer_and_out_of_the_pos_closing()
    {
        var receipts = new[] { Bill("B1", 50m), Bill("C1", 300m, credit: true, customer: "AL AIN HOTEL 4STAR") };

        var closing = ShiftCalculator.Close(Opening, receipts, new Dictionary<string, decimal> { ["Cash Counter 1"] = 150m },
            new TenderModes("Cash Counter 1", "Credit Card"), Opening.OpenedAt.AddHours(8), Money);

        Assert.Equal(150m, closing.Modes.Single(m => m.ModeOfPayment == "Cash Counter 1").Expected);
        Assert.Equal(1, closing.Sales);           // the POS Closing Shift lists the till bills only
        Assert.Equal(50m, closing.GrandTotal);
    }

    [Fact]
    public void The_shift_report_shows_credit_as_its_own_payment_and_per_customer_and_still_balances()
    {
        var receipts = new[]
        {
            Bill("B1", 50m),
            Bill("C1", 300m, credit: true, customer: "AL AIN HOTEL 4STAR"),
            Bill("C2", 200m, credit: true, customer: "AL AIN PALACE HOTEL", cashier: "Bibek"),
            Bill("C3", 100m, credit: true, customer: "AL AIN HOTEL 4STAR"),
        };
        var closing = ShiftCalculator.Close(Opening, receipts, new Dictionary<string, decimal> { ["Cash Counter 1"] = 150m },
            new TenderModes("Cash Counter 1", "Credit Card"), Opening.OpenedAt.AddHours(8), Money);

        var d = ShiftReport.Build(Opening, closing, receipts, Array.Empty<ApprovalRecord>(), [], "Cash Counter 1", _ => "DAIRY", Money);

        Assert.Equal(650m, d.NetSales);
        Assert.Equal(4, d.Sales);
        var credit = d.Payments.Single(p => p.Name == ShiftReport.CreditPayment);
        Assert.Equal(600m, credit.Amount);
        Assert.Equal(3, credit.Count);
        Assert.Equal(d.NetSales, d.Payments.Sum(p => p.Amount));
        Assert.Equal(["AL AIN HOTEL 4STAR", "AL AIN PALACE HOTEL"], d.CreditCustomers.Select(c => c.Name));
        Assert.Equal(400m, d.CreditCustomers[0].Amount);
        Assert.Equal(2, d.CreditCustomers[0].Count);
        Assert.Equal(200m, d.Cashiers.Single(c => c.Cashier == "Bibek").Payments.Single(p => p.Name == ShiftReport.CreditPayment).Amount);
        Assert.Equal(M("30.95"), d.Vat);           // VAT of the credit bills is included
    }

    [Fact]
    public void A_day_end_adds_up_credit_per_customer_over_the_shifts()
    {
        ShiftForDayEnd Shift(string id, params (string Customer, decimal Amount)[] credit)
        {
            var details = new ShiftReportDetails(null, null, credit.Length, 0, 0m, 0m, credit.Sum(c => c.Amount), 0m, 0m, credit.Sum(c => c.Amount), 0m, 0m,
                [new NamedAmount(ShiftReport.CreditPayment, credit.Sum(c => c.Amount), credit.Length)], [], [], new ShiftActivity(0, 0, 0, 0, 0m, 0, 0m, 0, 0))
            {
                CreditCustomers = credit.GroupBy(c => c.Customer).Select(g => new NamedAmount(g.Key, g.Sum(c => c.Amount), g.Count())).ToList(),
            };
            var opening = Opening with { ClientId = id };
            return new ShiftForDayEnd(opening, new ShiftClosing(id, opening.OpenedAt.AddHours(1), [], 0, 0, 0m, 0m, 0m), details);
        }

        var day = DayEndReport.Combine([Shift("S1", ("HOTEL A", 100m)), Shift("S2", ("HOTEL A", 50m), ("HOTEL B", 30m))], 0, 0m, Money);

        Assert.Equal(150m, day.Totals.CreditCustomers.Single(c => c.Name == "HOTEL A").Amount);
        Assert.Equal(2, day.Totals.CreditCustomers.Single(c => c.Name == "HOTEL A").Count);
        Assert.Equal(180m, day.Totals.Payments.Single(p => p.Name == ShiftReport.CreditPayment).Amount);
        Assert.Equal(3, day.Totals.Payments.Single(p => p.Name == ShiftReport.CreditPayment).Count);
    }
}
