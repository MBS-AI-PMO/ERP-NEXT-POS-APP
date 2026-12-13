using TillPOS.Core.Money;
using TillPOS.Core.Reports;
using TillPOS.Core.Sales;
using TillPOS.Core.Security;
using TillPOS.Core.Shifts;
using static TillPOS.Tests.TestUtil;

namespace TillPOS.Tests.Core;

/// <summary>The Reports window's calculators: read-only figures over stored bills, with the same arithmetic as the Z report.</summary>
public class SalesReportsTests
{
    private static readonly MoneySettings Money = new(2, RoundingMethod.Bankers, 0.25m);
    private const string Cash = "Cash Counter 1";
    private const string Card = "Credit Card";
    private static bool IsCash(string mode) => mode == Cash;
    private static bool IsCard(string mode) => mode == Card;
    private static readonly TimeSpan Uae = TimeSpan.FromHours(4);

    private static DateTimeOffset At(int month, int day, int hour = 10) => new(2026, month, day, hour, 0, 0, Uae);

    private static ReceiptPayment CashPay(decimal amount) => new(Cash, amount);
    private static ReceiptPayment CardPay(decimal amount) => new(Card, amount);

    private static ReceiptLine Line(decimal qty, decimal priceListRate, decimal amount, string item = "MILK") =>
        new(1, item, item == "MILK" ? "Milk" : item, null, "PCS", 1m, qty, priceListRate, qty == 0m ? 0m : amount / qty, amount, null, null, false, null);

    private static Receipt Bill(string id, decimal grand, ReceiptPayment[] payments, decimal change = 0m, decimal rounding = 0m,
        DateTimeOffset? at = null, ReceiptKind kind = ReceiptKind.Sale, bool credit = false, bool delivery = false,
        string cashier = "Sajjad", string? counter = "Counter 1", string? customer = null, ReceiptLine[]? lines = null, string? reason = null)
    {
        var net = Math.Round(grand / 1.05m, 2);
        return new Receipt(id, kind, null, "S1", cashier.ToLowerInvariant(), at ?? At(11, 15),
            lines ?? [Line(kind == ReceiptKind.Return ? -1m : 1m, Math.Abs(grand), grand)],
            grand, net, grand - net, grand, false, 0m, 0m, payments, change, rounding, kind == ReceiptKind.Return ? "sup" : null)
        {
            IsCredit = credit,
            IsDelivery = delivery,
            CashierName = cashier,
            CounterName = counter,
            Customer = customer,
            CustomerName = customer,
            Reason = reason,
        };
    }

    private static Delivery Del(string id, DeliveryStatus status, DateTimeOffset created, DateTimeOffset? closed, decimal worth) =>
        new(id, status, created, "S1", "sajjad", "Sajjad", "Counter 1", Bill(id, worth, [], at: created, delivery: true), worth, worth)
        {
            ClosedAt = closed,
        };

    private static ReportFilter Filter(DateOnly from, DateOnly to, PaymentFilter payment = PaymentFilter.All,
        ReportGrouping grouping = ReportGrouping.Month, string? cashier = null, string? counter = null) =>
        new(from, to, cashier, counter, payment, grouping);

    [Fact]
    public void Day_is_the_shop_date()
    {
        Assert.Equal(new DateOnly(2026, 11, 10), SalesReports.DayOf(new DateTimeOffset(2026, 11, 9, 21, 30, 0, TimeSpan.Zero)));
        Assert.Equal(new DateOnly(2026, 11, 9), SalesReports.DayOf(new DateTimeOffset(2026, 11, 9, 19, 59, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void Weeks_start_on_monday_and_months_on_the_first()
    {
        Assert.Equal(new DateOnly(2026, 11, 9), SalesReports.PeriodStart(new DateOnly(2026, 11, 12), ReportGrouping.Week));
        Assert.Equal(new DateOnly(2026, 11, 9), SalesReports.PeriodStart(new DateOnly(2026, 11, 9), ReportGrouping.Week));
        Assert.Equal(new DateOnly(2026, 11, 9), SalesReports.PeriodStart(new DateOnly(2026, 11, 15), ReportGrouping.Week));
        Assert.Equal(new DateOnly(2026, 11, 1), SalesReports.PeriodStart(new DateOnly(2026, 11, 12), ReportGrouping.Month));
        Assert.Equal(new DateOnly(2026, 11, 12), SalesReports.PeriodStart(new DateOnly(2026, 11, 12), ReportGrouping.Day));
    }

    [Fact]
    public void Period_labels()
    {
        Assert.Equal("2026-11-09", SalesReports.PeriodLabel(new DateOnly(2026, 11, 9), ReportGrouping.Day));
        Assert.Equal("Week of 2026-11-09", SalesReports.PeriodLabel(new DateOnly(2026, 11, 9), ReportGrouping.Week));
        Assert.Equal("2026-11", SalesReports.PeriodLabel(new DateOnly(2026, 11, 1), ReportGrouping.Month));
    }

    [Fact]
    public void Split_bill_cash_kept_excludes_change()
    {
        var bill = Bill("B1", M("27.99"), [CardPay(10m), CashPay(90m)], change: M("72.00"), rounding: M("0.01"));

        var money = SalesReports.Money(bill, IsCash, IsCard);

        Assert.Equal(new PaymentSplit(M("18.00"), 10m, M("18.00"), 10m, 0m), money);
    }

    [Fact]
    public void Cash_and_card_only_bills_are_not_split_and_credit_is_the_grand_total()
    {
        Assert.Equal(new PaymentSplit(28m, 0m, 0m, 0m, 0m), SalesReports.Money(Bill("B1", M("27.90"), [CashPay(50m)], change: 22m), IsCash, IsCard));
        Assert.Equal(new PaymentSplit(0m, M("13.58"), 0m, 0m, 0m), SalesReports.Money(Bill("B2", M("13.58"), [CardPay(M("13.58"))]), IsCash, IsCard));
        Assert.Equal(new PaymentSplit(0m, 0m, 0m, 0m, 300m), SalesReports.Money(Bill("C1", 300m, [], credit: true), IsCash, IsCard));
    }

    [Fact]
    public void Cash_filter_includes_split_and_excludes_card_only_and_credit()
    {
        var cash = Bill("B1", 28m, [CashPay(28m)]);
        var card = Bill("B2", M("13.58"), [CardPay(M("13.58"))]);
        var split = Bill("B3", M("27.99"), [CardPay(10m), CashPay(90m)], change: 72m);
        var credit = Bill("C1", 300m, [], credit: true);
        var bills = new[] { cash, card, split, credit };
        var nov = Filter(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));

        Assert.Equal([cash, split], SalesReports.Apply(bills, nov with { Payment = PaymentFilter.Cash }, IsCash, IsCard));
        Assert.Equal([card, split], SalesReports.Apply(bills, nov with { Payment = PaymentFilter.Card }, IsCash, IsCard));
        Assert.Equal([split], SalesReports.Apply(bills, nov with { Payment = PaymentFilter.Split }, IsCash, IsCard));
        Assert.Equal([credit], SalesReports.Apply(bills, nov with { Payment = PaymentFilter.Credit }, IsCash, IsCard));
        Assert.Equal(bills, SalesReports.Apply(bills, nov, IsCash, IsCard));
    }

    [Fact]
    public void Filter_takes_the_shop_dates_inclusive_and_the_cashier_and_counter()
    {
        var late = Bill("B1", 10m, [CashPay(10m)], at: new DateTimeOffset(2026, 11, 30, 21, 0, 0, TimeSpan.Zero));   // 1 Dec in the shop
        var first = Bill("B2", 10m, [CashPay(10m)], at: At(11, 1, 0));
        var last = Bill("B3", 10m, [CashPay(10m)], at: At(11, 30, 23), cashier: "Bibek", counter: "Counter 2");
        var oldBill = Bill("B4", 10m, [CashPay(10m)], cashier: "x") with { CashierName = null };
        var bills = new[] { late, first, last, oldBill };
        var nov = Filter(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));

        Assert.Equal([first, last, oldBill], SalesReports.Apply(bills, nov, IsCash, IsCard));
        Assert.Equal([last], SalesReports.Apply(bills, nov with { Cashier = "Bibek" }, IsCash, IsCard));
        Assert.Equal([oldBill], SalesReports.Apply(bills, nov with { Cashier = "x" }, IsCash, IsCard));
        Assert.Equal([last], SalesReports.Apply(bills, nov with { Counter = "Counter 2" }, IsCash, IsCard));
    }

    private static Receipt[] MixedShift() =>
    [
        Bill("B1", M("27.90"), [CashPay(50m)], change: 22m, rounding: M("0.10"), at: At(11, 15, 9)),
        Bill("B2", M("13.58"), [CardPay(M("13.58"))], at: At(11, 15, 10), lines: [Line(2m, M("7.79"), M("13.58"))]),   // an offer: 2.00 off
        Bill("B3", M("27.99"), [CardPay(10m), CashPay(90m)], change: 72m, rounding: M("0.01"), at: At(11, 15, 11)),
        Bill("C1", 300m, [], credit: true, customer: "AL AIN HOTEL 4STAR", at: At(11, 15, 12)),
        Bill("R1", M("-6.79"), [CashPay(M("-6.75"))], rounding: M("0.04"), kind: ReceiptKind.Return, at: At(11, 15, 13)),
    ];

    [Fact]
    public void Summary_equals_the_shift_report_for_the_same_bills()
    {
        var bills = MixedShift();
        var opening = new ShiftOpening("S1", "sajjad", "Al Ain Counter 1", At(11, 15, 8), [CashPay(100m)]) { CashMode = Cash, CardMode = Card };
        var closing = ShiftCalculator.Close(opening, bills, new Dictionary<string, decimal> { [Cash] = 139m },
            new TenderModes(Cash, Card), At(11, 15, 20), Money);
        var details = ShiftReport.Build(opening, closing, bills, Array.Empty<ApprovalRecord>(), [], Cash, _ => "DAIRY", Money);

        var s = SalesReports.Summarize(bills, Money, IsCash, IsCard);

        Assert.Equal(details.Sales, s.Bills);
        Assert.Equal(details.Returns, s.Returns);
        Assert.Equal(details.GrossSales, s.Gross);
        Assert.Equal(details.SalesAmount, s.Sales);
        Assert.Equal(details.ReturnsAmount, s.ReturnsAmount);
        Assert.Equal(details.LineDiscount, s.Offers);
        Assert.Equal(M("2.00"), s.Offers);
        Assert.Equal(details.Rounding, s.Rounding);
        Assert.Equal(details.NetSales, s.NetSales);
        Assert.Equal(details.Vat, s.Vat);
        Assert.Equal(details.NetExclVat, s.NetExclVat);
        Assert.Equal(details.Payments.Sum(p => p.Amount), s.Money.CashKept + s.Money.Card + s.Money.Credit);
        Assert.Equal(new PaymentSplit(M("39.25"), M("23.58"), 18m, 10m, 300m), s.Money);
    }

    [Fact]
    public void By_period_groups_by_the_shop_day()
    {
        var bills = new[]
        {
            Bill("B1", 10m, [CashPay(10m)], at: At(11, 9)),
            Bill("B2", 20m, [CashPay(20m)], at: new DateTimeOffset(2026, 11, 9, 21, 30, 0, TimeSpan.Zero)),   // 10 Nov in the shop
            Bill("B3", 30m, [CashPay(30m)], at: At(11, 16)),
        };

        var days = SalesReports.ByPeriod(bills, Money, IsCash, IsCard, ReportGrouping.Day);
        var weeks = SalesReports.ByPeriod(bills, Money, IsCash, IsCard, ReportGrouping.Week);

        Assert.Equal(["2026-11-09", "2026-11-10", "2026-11-16"], days.Select(d => d.Period));
        Assert.Equal([10m, 20m, 30m], days.Select(d => d.Summary.NetSales));
        Assert.Equal(["Week of 2026-11-09", "Week of 2026-11-16"], weeks.Select(w => w.Period));
        Assert.Equal(new DateOnly(2026, 11, 16), weeks[1].Start);
        Assert.Equal([30m, 30m], weeks.Select(w => w.Summary.NetSales));
    }

    [Fact]
    public void By_type_separates_counter_delivery_and_credit()
    {
        var bills = new[]
        {
            Bill("K1", 20m, [CashPay(20m)], at: At(11, 10)),
            Bill("D1", 45m, [CashPay(45m)], delivery: true, at: At(11, 12)),
            Bill("C1", 300m, [], credit: true, customer: "HOTEL", at: At(11, 15)),
            Bill("CR1", -50m, [], credit: true, customer: "HOTEL", kind: ReceiptKind.Return, at: At(11, 16)),
            Bill("R1", M("-6.79"), [CashPay(M("-6.75"))], rounding: M("0.04"), kind: ReceiptKind.Return, at: At(11, 17)),
        };
        var deliveries = new[]
        {
            Del("D1", DeliveryStatus.Paid, At(10, 30), At(11, 12), 45m),        // made before the range, paid in it
            Del("D2", DeliveryStatus.Open, At(11, 20), null, 30m),              // made, still out
            Del("D3", DeliveryStatus.Cancelled, At(11, 5), At(11, 6), 12m),     // made and cancelled in the range
        };

        var rows = SalesReports.ByType(bills, deliveries, Filter(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30)), Money, IsCash, IsCard);

        var row = Assert.Single(rows);
        Assert.Equal("2026-11", row.Period);
        Assert.Equal(new DateOnly(2026, 11, 1), row.Start);
        Assert.Equal((1, 20m), (row.CounterCount, row.CounterAmount));
        Assert.Equal((2, 42m), (row.DeliveryMadeCount, row.DeliveryMadeWorth));
        Assert.Equal((1, 45m), (row.DeliveryPaidCount, row.DeliveryPaidAmount));
        Assert.Equal((1, 30m), (row.DeliveryUnpaidCount, row.DeliveryUnpaidWorth));
        Assert.Equal((1, 12m), (row.DeliveryCancelledCount, row.DeliveryCancelledWorth));
        Assert.Equal((1, 300m), (row.CreditCount, row.CreditAmount));
        Assert.Equal(-50m, row.CreditReturns);
        Assert.Equal((1, M("-6.79")), (row.ReturnsCount, row.ReturnsAmount));
        Assert.Equal(new PaymentSplit(M("58.25"), 0m, 0m, 0m, 250m), row.Money);
    }

    [Fact]
    public void Unpaid_at_period_end_counts_deliveries_paid_after_it()
    {
        var bills = new[] { Bill("D1", 45m, [CashPay(45m)], delivery: true, at: At(12, 2)) };
        var deliveries = new[] { Del("D1", DeliveryStatus.Paid, At(11, 28), At(12, 2), 45m) };

        var rows = SalesReports.ByType(bills, deliveries, Filter(new DateOnly(2026, 11, 1), new DateOnly(2026, 12, 31)), Money, IsCash, IsCard);

        Assert.Equal(["2026-11", "2026-12"], rows.Select(r => r.Period));
        Assert.Equal((1, 0, 1, 45m), (rows[0].DeliveryMadeCount, rows[0].DeliveryPaidCount, rows[0].DeliveryUnpaidCount, rows[0].DeliveryUnpaidWorth));
        Assert.Equal((0, 1, 45m, 0), (rows[1].DeliveryMadeCount, rows[1].DeliveryPaidCount, rows[1].DeliveryPaidAmount, rows[1].DeliveryUnpaidCount));
    }

    [Fact]
    public void Item_movement_sums_sold_and_returned()
    {
        var bills = new[]
        {
            Bill("B1", M("20.37"), [CashPay(M("20.50"))], rounding: M("0.13"), lines: [Line(3m, M("6.79"), M("20.37"))]),
            Bill("R1", M("-6.79"), [CashPay(M("-6.75"))], rounding: M("0.04"), kind: ReceiptKind.Return, lines: [Line(-1m, M("6.79"), M("-6.79"))]),
        };

        var item = Assert.Single(SalesReports.ItemMovement(bills, _ => "DAIRY", Money));

        Assert.Equal(new ItemRow("MILK", "Milk", "DAIRY", "PCS", 3m, 1m, 2m, M("13.58")), item);
    }

    [Fact]
    public void By_cashier_departments_and_credit_customers()
    {
        var bills = MixedShift().Append(Bill("B9", 10m, [CardPay(10m)], cashier: "Bibek", lines: [Line(1m, 10m, 10m, "BREAD")])).ToArray();

        var cashiers = SalesReports.ByCashier(bills, Money, IsCash, IsCard);
        var departments = SalesReports.Departments(bills, code => code == "BREAD" ? "BAKERY" : "DAIRY", Money);
        var customers = SalesReports.CreditCustomers(bills, Money);

        Assert.Equal(["Sajjad", "Bibek"], cashiers.Select(c => c.Cashier));
        Assert.Equal((5, M("362.83")), (cashiers[0].Bills, cashiers[0].Net));
        Assert.Equal(new PaymentSplit(0m, 10m, 0m, 0m, 0m), cashiers[1].Money);
        Assert.Equal([new NamedTotal("DAIRY", 5, M("362.68")), new NamedTotal("BAKERY", 1, 10m)], departments);
        Assert.Equal([new NamedTotal("AL AIN HOTEL 4STAR", 1, 300m)], customers);
    }

    [Fact]
    public void Shifts_show_the_figures_as_closed_and_an_open_shift_as_zeros()
    {
        var closedOpening = new ShiftOpening("S1", "sajjad", "Al Ain Counter 1", At(11, 15, 8), [CashPay(100m)]) { CounterName = "Counter 1", CashierName = "Sajjad" };
        var closing = new ShiftClosing("S1", At(11, 15, 20),
            [new ShiftModeSummary(Cash, 100m, 400m, 395m, -5m), new ShiftModeSummary(Card, 0m, 250m, 250m, 0m)], 10, 1, 650m, 619m, 31m);
        var openOpening = new ShiftOpening("S2", "bibek", "Al Ain Counter 1", At(11, 16, 8), []);

        var rows = SalesReports.Shifts([(closedOpening, closing), (openOpening, null)], IsCash, IsCard);

        Assert.Equal(new ShiftRow("S1", "Counter 1", "Sajjad", At(11, 15, 8), At(11, 15, 20), 400m, 395m, -5m, 250m, 250m, 0m), rows[0]);
        Assert.Equal(new ShiftRow("S2", "Al Ain Counter 1", "bibek", At(11, 16, 8), null, 0m, 0m, 0m, 0m, 0m, 0m), rows[1]);
    }

    [Fact]
    public void Activity_lists_approvals_events_and_returns_newest_first()
    {
        var approvals = new[] { new ApprovalRecord("A1", ApprovalAction.LineVoid, "sajjad", "sup", "S1", "B1", "MILK", M("6.79"), null, At(11, 15, 9)) };
        var events = new[] { new ShiftEvent("S1", ShiftEventKind.Reprint, "sajjad", At(11, 15, 11)) };
        var returns = new[] { Bill("R1", M("-6.79"), [CashPay(M("-6.75"))], kind: ReceiptKind.Return, at: At(11, 15, 10), reason: "Damaged") };

        var rows = SalesReports.Activity(approvals, events, returns);

        Assert.Equal(
        [
            new ActivityRow(At(11, 15, 11), "Reprint", "sajjad", null, null, null, 0m, null),
            new ActivityRow(At(11, 15, 10), "Return", "Sajjad", "sup", "R1", null, M("-6.79"), "Damaged"),
            new ActivityRow(At(11, 15, 9), "LineVoid", "sajjad", "sup", "B1", "MILK", M("6.79"), null),
        ], rows);
    }
}
