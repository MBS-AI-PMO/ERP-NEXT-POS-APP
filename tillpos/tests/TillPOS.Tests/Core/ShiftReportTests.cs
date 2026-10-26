using TillPOS.Core.Catalog;
using TillPOS.Core.Money;
using TillPOS.Core.Sales;
using TillPOS.Core.Security;
using TillPOS.Core.Shifts;
using TillPOS.Tests.Fakes;
using static TillPOS.Tests.TestUtil;

namespace TillPOS.Tests.Core;

public class DepartmentsTests
{
    /// <summary>All Item Groups(1,16) > {Products(2,13) > {BAKERY(3,8) > Bread(4,7) > White Bread(5,6), BUTCHERY(9,12) > Mutton(10,11)},
    /// Raw Material(14,15)} — as on the shop's ERPNext, Products is not the root's only child.</summary>
    private static InMemoryCatalog Shop()
    {
        var c = new InMemoryCatalog();
        c.Groups.AddRange([
            new ItemGroupNode("All Item Groups", null, 1, 16),
            new ItemGroupNode("Products", "All Item Groups", 2, 13),
            new ItemGroupNode("Raw Material", "All Item Groups", 14, 15),
            new ItemGroupNode("BAKERY", "Products", 3, 8),
            new ItemGroupNode("Bread", "BAKERY", 4, 7),
            new ItemGroupNode("White Bread", "Bread", 5, 6),
            new ItemGroupNode("BUTCHERY", "Products", 9, 12),
            new ItemGroupNode("Mutton", "BUTCHERY", 10, 11),
        ]);
        c.Items.Add(new Item("BREAD", "White bread", "White Bread", null, "PCS", false, true));
        c.Items.Add(new Item("MUTTON", "Mutton Kenya", "Mutton", null, "Kg", false, true));
        c.Items.Add(new Item("DEPT", "Butchery misc", "BUTCHERY", null, "PCS", false, true));
        c.Items.Add(new Item("LOST", "Unknown group", "Gone", null, "PCS", false, true));
        return c;
    }

    [Theory]
    [InlineData("BREAD", "BAKERY")]          // deep below a department
    [InlineData("MUTTON", "BUTCHERY")]
    [InlineData("DEPT", "BUTCHERY")]         // the department itself
    [InlineData("LOST", "Gone")]             // a group the till does not have: its own name
    [InlineData("NOPE", "OTHER")]            // an item the till does not have
    [InlineData("RAW", "Raw Material")]      // a group nearer the root is its own department
    public void The_department_is_two_levels_below_the_root(string item, string department)
    {
        var shop = Shop();
        shop.Items.Add(new Item("RAW", "Raw", "Raw Material", null, "PCS", false, true));
        Assert.Equal(department, Departments.Of(shop, item));
    }
}

public class ShiftReportTests
{
    private const string Shift = "TILL1-SHIFT-1";
    private static readonly DateTimeOffset At = new(2026, 10, 26, 9, 0, 0, TimeSpan.FromHours(4));
    private static readonly MoneySettings Money = new(2, RoundingMethod.Bankers, 0.25m);
    private static readonly ShiftOpening Opening = new(Shift, "simran", "Al Ain Counter 1", At, [new ReceiptPayment("Cash", 200m)])
        { CashMode = "Cash", CardMode = "Card" };

    private static ReceiptLine Line(string code, decimal qty, decimal listRate, decimal rate) =>
        new(1, code, code, null, "PCS", 1m, qty, listRate, rate, qty * rate, null, null, false, null);

    private static Receipt Bill(string id, string cashier, int minute, ReceiptKind kind, ReceiptLine[] lines, decimal change,
        ReceiptPayment[] payments, decimal rounding = 0m, string shift = Shift)
    {
        var grand = lines.Sum(l => l.Amount);
        return new Receipt(id, kind, null, shift, cashier.ToLowerInvariant(), At.AddMinutes(minute), lines, grand,
            Math.Round(grand / 1.05m, 2), grand - Math.Round(grand / 1.05m, 2), grand, rounding != 0m, grand + rounding, rounding,
            payments, change, rounding, null) { CashierName = cashier };
    }

    private static ApprovalRecord Approval(ApprovalAction action, decimal amount, string shift = Shift) =>
        new(Guid.NewGuid().ToString(), action, "simran", "sup", shift, null, null, amount, null, At);

    private static ShiftReportDetails Build()
    {
        var receipts = new[]
        {
            // Simran: 2 x bread at 4.00 on offer for 3.50 (list 8.00, charged 7.00), paid 10 cash, 3.00 change.
            Bill("B2", "Simran", 10, ReceiptKind.Sale, [Line("BREAD", 2, 4m, M("3.50"))], 3m, [new ReceiptPayment("Cash", 10m)]),
            // Sajjad: mutton 30.00 by card, rounded total +0.00; and a 1.00 bread refund in cash.
            Bill("B1", "Sajjad", 5, ReceiptKind.Sale, [Line("MUTTON", 1, 30m, 30m)], 0m, [new ReceiptPayment("Card", 30m)]),
            Bill("B3", "Sajjad", 20, ReceiptKind.Return, [Line("BREAD", -1, 4m, M("3.50"))], 0m, [new ReceiptPayment("Cash", M("-3.50"))]),
            // Simran: cash bill rounded up by 0.05.
            Bill("B4", "Simran", 30, ReceiptKind.Sale, [Line("MUTTON", 1, M("2.20"), M("2.20"))], M("0.25"),
                [new ReceiptPayment("Cash", M("2.50"))], rounding: M("0.05")),
            // Another shift's bill is ignored.
            Bill("X", "Simran", 1, ReceiptKind.Sale, [Line("BREAD", 1, 4m, 4m)], 0m, [new ReceiptPayment("Cash", 4m)], shift: "OTHER"),
        };
        var closing = ShiftCalculator.Close(Opening, receipts, new Dictionary<string, decimal> { ["Cash"] = 205m, ["Card"] = 30m },
            new TenderModes("Cash", "Card"), At.AddHours(8), Money);
        var approvals = new[]
        {
            Approval(ApprovalAction.LineVoid, M("4.00")), Approval(ApprovalAction.LineVoid, M("1.50")),
            Approval(ApprovalAction.BillVoid, M("12.00")), Approval(ApprovalAction.HeldBillDelete, 0m),
            Approval(ApprovalAction.NoSaleDrawerOpen, 0m), Approval(ApprovalAction.ReturnWithoutReceipt, M("3.50")),
            Approval(ApprovalAction.LineVoid, 99m, shift: "OTHER"),
        };
        var events = new[]
        {
            new ShiftEvent(Shift, ShiftEventKind.Hold, "Simran", At), new ShiftEvent(Shift, ShiftEventKind.Hold, "Simran", At),
            new ShiftEvent(Shift, ShiftEventKind.Recall, "Simran", At), new ShiftEvent("OTHER", ShiftEventKind.Hold, "Simran", At),
        };
        return ShiftReport.Build(Opening, closing, receipts, approvals, events, "Cash",
            code => code == "BREAD" ? "BAKERY" : "BUTCHERY", Money);
    }

    [Fact]
    public void Sales_details_add_up_from_gross_to_net()
    {
        var d = Build();

        Assert.Equal(("B1", "B4"), (d.FirstBill, d.LastBill));           // oldest and newest bill of the shift
        Assert.Equal((3, 1), (d.Sales, d.Returns));
        Assert.Equal(M("1.00"), d.LineDiscount);                          // 2 x (4.00 − 3.50)
        Assert.Equal(M("39.20"), d.SalesAmount);                          // 7.00 + 30.00 + 2.20
        Assert.Equal(M("40.20"), d.GrossSales);
        Assert.Equal(M("-3.50"), d.ReturnsAmount);
        Assert.Equal(M("0.05"), d.Rounding);
        Assert.Equal(M("35.75"), d.NetSales);
        Assert.Equal(M("13.07"), d.AverageBill);                          // 39.20 / 3
    }

    [Fact]
    public void Payments_are_after_change_and_refunds()
    {
        var d = Build();
        // Cash: 10 − 3 − 3.50 + 2.50 − 0.25 = 5.75; card 30.
        Assert.Equal([new NamedAmount("Cash", M("5.75")), new NamedAmount("Card", 30m)], d.Payments);
        Assert.Equal(d.NetSales, d.Payments.Sum(p => p.Amount));                 // net sales reconcile with what was taken
        Assert.Equal(d.NetSales, d.Cashiers.Sum(c => c.Amount));
    }

    [Fact]
    public void Departments_and_cashiers_are_biggest_first_and_net_of_returns()
    {
        var d = Build();

        Assert.Equal([new NamedAmount("BUTCHERY", M("32.20")), new NamedAmount("BAKERY", M("3.50"))], d.Departments);
        Assert.Equal(2, d.Cashiers.Count);
        Assert.Equal(("Sajjad", 2, M("26.50")), (d.Cashiers[0].Cashier, d.Cashiers[0].Bills, d.Cashiers[0].Amount));
        Assert.Equal([new NamedAmount("Card", 30m), new NamedAmount("Cash", M("-3.50"))], d.Cashiers[0].Payments);
        Assert.Equal(("Simran", 2, M("9.25")), (d.Cashiers[1].Cashier, d.Cashiers[1].Bills, d.Cashiers[1].Amount));   // 7.00 + 2.20 + 0.05 rounding
        Assert.Equal([new NamedAmount("Cash", M("9.25"))], d.Cashiers[1].Payments);   // 10 − 3 + 2.50 − 0.25
    }

    [Fact]
    public void Holds_recalls_and_voids_of_the_shift_are_counted()
    {
        Assert.Equal(new ShiftActivity(2, 1, 1, 2, M("5.50"), 1, M("12.00"), 1, 1), Build().Activity);
    }
}
