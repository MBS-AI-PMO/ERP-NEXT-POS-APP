using TillPOS.Core.Money;
using TillPOS.Core.Sales;
using TillPOS.Core.Shifts;

namespace TillPOS.Tests.Core;

public class DayEndReportTests
{
    private static readonly TimeSpan Gulf = TimeSpan.FromHours(4);
    private static readonly MoneySettings Money = new(2, RoundingMethod.Bankers, 0.25m);

    private static ShiftForDayEnd Shift(string id, string cashier, int hour, int hours, string cashMode, decimal cash, decimal card,
        ShiftActivity? activity = null, int day = 3, decimal counted = -1m, int deliveries = 0, decimal deliveriesTotal = 0m)
    {
        var opened = new DateTimeOffset(2026, 11, day, hour, 0, 0, Gulf);
        var opening = new ShiftOpening(id, cashier.ToLowerInvariant(), "Al Ain Counter 1", opened, [new ReceiptPayment(cashMode, 100m)])
        {
            CashierName = cashier,
            CounterName = "Counter 1",
            CashMode = cashMode,
            CardMode = "Credit Card",
        };
        var countedCash = counted < 0m ? 100m + cash : counted;
        var closing = new ShiftClosing(id, opened.AddHours(hours),
            [new ShiftModeSummary(cashMode, 100m, 100m + cash, countedCash, countedCash - 100m - cash), new ShiftModeSummary("Credit Card", 0m, card, card, 0m)],
            10, 1, cash + card, Math.Round((cash + card) / 1.05m, 2), cash + card - Math.Round((cash + card) / 1.05m, 2))
        {
            ClosedByName = cashier,
        };
        var details = new ShiftReportDetails($"{id}-first", $"{id}-last", 10, 1, cash + card + 6m, 5m, cash + card + 1m, -1m, 0m, cash + card,
            closing.TotalTaxes, closing.NetTotal,
            [new NamedAmount(cashMode, cash), new NamedAmount("Credit Card", card)],
            [new NamedAmount("BAKERY", cash), new NamedAmount("BUTCHERY", card)],
            [new CashierSales(cashier, 11, cash + card, [new NamedAmount(cashMode, cash), new NamedAmount("Credit Card", card)])],
            activity ?? new ShiftActivity(1, 1, 0, 2, 3m, 0, 0m, 0, 0, Reprints: 1));
        return new ShiftForDayEnd(opening, closing, details, deliveries, deliveriesTotal);
    }

    [Fact]
    public void Two_cashiers_on_one_till_are_both_on_the_report_with_the_day_totals()
    {
        var data = DayEndReport.Combine(
            [Shift("S1", "Sajjad Ali", 6, 8, "Cash Counter 1", 1389.50m, 900.68m, deliveries: 5, deliveriesTotal: 192.09m),
             Shift("S2", "Bibek Poudel", 14, 8, "Cash Counter 1", 800m, 200m, deliveries: 1, deliveriesTotal: 10m)],
            deliveriesOut: 2, deliveriesOutTotal: 45m, Money);

        Assert.Equal(new DateTimeOffset(2026, 11, 3, 6, 0, 0, Gulf), data.From);
        Assert.Equal(new DateTimeOffset(2026, 11, 3, 22, 0, 0, Gulf), data.To);
        Assert.Equal(["Sajjad Ali", "Bibek Poudel"], data.Shifts.Select(s => s.Cashier));
        Assert.Equal(3290.18m, data.Totals.NetSales);
        Assert.Equal(20, data.Totals.Sales);
        Assert.Equal(2, data.Totals.Returns);
        Assert.Equal(["Sajjad Ali", "Bibek Poudel"], data.Totals.Cashiers.Select(c => c.Cashier));
        Assert.Equal(2290.18m, data.Totals.Cashiers[0].Amount);
        Assert.Equal(1000m, data.Totals.Cashiers[1].Amount);
        Assert.Equal("S1-first", data.Totals.FirstBill);
        Assert.Equal("S2-last", data.Totals.LastBill);
        Assert.Equal(6, data.DeliveriesPaid);
        Assert.Equal(202.09m, data.DeliveriesPaidTotal);
        Assert.Equal(2, data.DeliveriesOut);
        Assert.Equal(45m, data.DeliveriesOutTotal);
    }

    [Fact]
    public void Payments_and_departments_add_up_across_the_shifts()
    {
        var data = DayEndReport.Combine(
            [Shift("S1", "A", 6, 8, "Cash Counter 1", 100m, 50m), Shift("S2", "B", 14, 8, "Cash Counter 1", 30m, 20m)], 0, 0m, Money);

        Assert.Equal(130m, data.Totals.Payments.Single(p => p.Name == "Cash Counter 1").Amount);
        Assert.Equal(70m, data.Totals.Payments.Single(p => p.Name == "Credit Card").Amount);
        Assert.Equal(200m, data.Totals.Payments.Sum(p => p.Amount));
        Assert.Equal(["BAKERY", "BUTCHERY"], data.Totals.Departments.Select(d => d.Name));   // biggest first
        Assert.Equal(130m, data.Totals.Departments[0].Amount);
    }

    [Fact]
    public void The_same_cashier_on_two_shifts_is_one_line_with_both_shifts_added()
    {
        var data = DayEndReport.Combine(
            [Shift("S1", "A", 6, 4, "Cash Counter 1", 100m, 50m), Shift("S2", "A", 12, 4, "Cash Counter 1", 30m, 20m)], 0, 0m, Money);

        var cashier = Assert.Single(data.Totals.Cashiers);
        Assert.Equal(22, cashier.Bills);
        Assert.Equal(200m, cashier.Amount);
        Assert.Equal(130m, cashier.Payments.Single(p => p.Name == "Cash Counter 1").Amount);
        Assert.Equal(2, data.Shifts.Count);    // the drawer counts stay per shift
    }

    [Fact]
    public void Holds_voids_and_reprints_add_up_across_the_shifts()
    {
        var data = DayEndReport.Combine(
            [Shift("S1", "A", 6, 4, "Cash Counter 1", 1m, 1m, new ShiftActivity(11, 11, 0, 12, 96.32m, 1, 5m, 0, 2, Reprints: 3)),
             Shift("S2", "B", 12, 4, "Cash Counter 1", 1m, 1m, new ShiftActivity(1, 2, 3, 4, 3.68m, 1, 5m, 1, 1, Reprints: 2))], 0, 0m, Money);

        var a = data.Totals.Activity;
        Assert.Equal(new ShiftActivity(12, 13, 3, 16, 100m, 2, 10m, 1, 3, Reprints: 5), a);
    }

    [Fact]
    public void The_differences_stay_with_each_shift_and_add_up_per_mode()
    {
        var data = DayEndReport.Combine(
            [Shift("S1", "A", 6, 4, "Cash Counter 1", 100m, 0m, counted: 195m), Shift("S2", "B", 12, 4, "Cash Counter 1", 100m, 0m, counted: 202m)],
            0, 0m, Money);

        Assert.Equal(-5m, data.Shifts[0].Modes.Single(m => m.ModeOfPayment == "Cash Counter 1").Difference);
        Assert.Equal(2m, data.Shifts[1].Modes.Single(m => m.ModeOfPayment == "Cash Counter 1").Difference);
        Assert.Equal(-3m, data.TotalDifferences.Single(d => d.Name == "Cash Counter 1").Amount);
    }

    [Fact]
    public void One_working_day_gives_no_warning_but_a_missed_day_end_does()
    {
        // 3 Nov 14:00 to 4 Nov 01:00, after a morning shift: one working day, whenever the Day End is run.
        var pastMidnight = DayEndReport.Combine(
            [Shift("S1", "A", 6, 8, "Cash Counter 1", 1m, 1m), Shift("S2", "B", 14, 11, "Cash Counter 1", 1m, 1m)], 0, 0m, Money);
        Assert.Null(DayEndReport.EarlierDate(pastMidnight, Gulf));

        var oneShift = DayEndReport.Combine([Shift("S1", "A", 22, 5, "Cash Counter 1", 1m, 1m)], 0, 0m, Money);
        Assert.Null(DayEndReport.EarlierDate(oneShift, Gulf));

        var missed = DayEndReport.Combine(
            [Shift("S1", "A", 6, 8, "Cash Counter 1", 1m, 1m, day: 2), Shift("S2", "B", 6, 8, "Cash Counter 1", 1m, 1m, day: 3)], 0, 0m, Money);
        Assert.Equal(new DateOnly(2026, 11, 2), DayEndReport.EarlierDate(missed, Gulf));

        var leftOpen = DayEndReport.Combine([Shift("S1", "A", 8, 72, "Cash Counter 1", 1m, 1m)], 0, 0m, Money);
        Assert.Equal(new DateOnly(2026, 11, 3), DayEndReport.EarlierDate(leftOpen, Gulf));
    }

    [Fact]
    public void Shifts_are_listed_oldest_first_whatever_order_they_come_in()
    {
        var data = DayEndReport.Combine(
            [Shift("S2", "B", 14, 4, "Cash Counter 1", 1m, 1m), Shift("S1", "A", 6, 4, "Cash Counter 1", 1m, 1m)], 0, 0m, Money);

        Assert.Equal(["S1", "S2"], data.Shifts.Select(s => s.ClientId));
        Assert.Equal("S1-first", data.Totals.FirstBill);
    }
}
