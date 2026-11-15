using TillPOS.Core.Money;

namespace TillPOS.Core.Shifts;

/// <summary>One closed shift going onto a Day End report, with its worked-out details and its paid deliveries.</summary>
public sealed record ShiftForDayEnd(ShiftOpening Opening, ShiftClosing Closing, ShiftReportDetails Details, int DeliveriesPaid = 0, decimal DeliveriesPaidTotal = 0m);

/// <summary>A shift's line on the Day End report: who worked it, when, and its blind count per payment mode.</summary>
public sealed record DayEndShift(string ClientId, string Cashier, string? ClosedBy, string? Counter, DateTimeOffset OpenedAt, DateTimeOffset ClosedAt,
    IReadOnlyList<ShiftModeSummary> Modes);

/// <summary>The Day End (Z) report of a till: every shift closed since its last Day End, added up. Stored as printed, so a
/// reprint shows the same figures.</summary>
public sealed record DayEndReportData(
    DateTimeOffset From,
    DateTimeOffset To,
    IReadOnlyList<DayEndShift> Shifts,
    ShiftReportDetails Totals,
    int DeliveriesPaid,
    decimal DeliveriesPaidTotal,
    int DeliveriesOut,
    decimal DeliveriesOutTotal)
{
    /// <summary>Counted minus expected per payment mode over all the shifts. Expected amounts are not added up: each shift's
    /// includes its own opening float.</summary>
    public IReadOnlyList<NamedAmount> TotalDifferences => Shifts.SelectMany(s => s.Modes)
        .GroupBy(m => m.ModeOfPayment)
        .Select(g => new NamedAmount(g.Key, g.Sum(m => m.Difference)))
        .ToList();
}

public static class DayEndReport
{
    /// <param name="deliveriesOut">Deliveries still out when the report is made (they stay for the next shift).</param>
    public static DayEndReportData Combine(IReadOnlyList<ShiftForDayEnd> shifts, int deliveriesOut, decimal deliveriesOutTotal, MoneySettings money)
    {
        if (shifts.Count == 0) throw new ArgumentException("A Day End report needs at least one closed shift.", nameof(shifts));
        decimal R(decimal v) => Rounder.Round(v, money);
        var ordered = shifts.OrderBy(s => s.Opening.OpenedAt).ThenBy(s => s.Opening.ClientId).ToList();
        var details = ordered.Select(s => s.Details).ToList();

        List<NamedAmount> Merge(IEnumerable<NamedAmount> amounts) => amounts
            .GroupBy(a => a.Name)
            .Select(g => new NamedAmount(g.Key, R(g.Sum(a => a.Amount)), g.Sum(a => a.Count)))
            .ToList();

        var cashiers = details.SelectMany(d => d.Cashiers)
            .GroupBy(c => c.Cashier)
            .Select(g => new CashierSales(g.Key, g.Sum(c => c.Bills), R(g.Sum(c => c.Amount)), Merge(g.SelectMany(c => c.Payments))))
            .OrderByDescending(c => c.Amount).ThenBy(c => c.Cashier, StringComparer.Ordinal)
            .ToList();

        var activity = new ShiftActivity(
            details.Sum(d => d.Activity.Holds), details.Sum(d => d.Activity.Recalls), details.Sum(d => d.Activity.HeldBillsDeleted),
            details.Sum(d => d.Activity.ItemVoids), R(details.Sum(d => d.Activity.ItemVoidAmount)),
            details.Sum(d => d.Activity.BillVoids), R(details.Sum(d => d.Activity.BillVoidAmount)),
            details.Sum(d => d.Activity.NoSaleDrawerOpens), details.Sum(d => d.Activity.ReturnsWithoutReceipt),
            details.Sum(d => d.Activity.Reprints));

        var totals = new ShiftReportDetails(
            details.Select(d => d.FirstBill).FirstOrDefault(b => b is not null),
            details.Select(d => d.LastBill).LastOrDefault(b => b is not null),
            details.Sum(d => d.Sales), details.Sum(d => d.Returns),
            R(details.Sum(d => d.GrossSales)), R(details.Sum(d => d.LineDiscount)), R(details.Sum(d => d.SalesAmount)),
            R(details.Sum(d => d.ReturnsAmount)), R(details.Sum(d => d.Rounding)), R(details.Sum(d => d.NetSales)),
            R(details.Sum(d => d.Vat)), R(details.Sum(d => d.NetExclVat)),
            Merge(details.SelectMany(d => d.Payments)),
            Merge(details.SelectMany(d => d.Departments)).Where(d => d.Amount != 0m)
                .OrderByDescending(d => d.Amount).ThenBy(d => d.Name, StringComparer.Ordinal).ToList(),
            cashiers, activity)
        {
            CreditCustomers = Merge(details.SelectMany(d => d.CreditCustomers))
                .OrderByDescending(c => c.Amount).ThenBy(c => c.Name, StringComparer.Ordinal).ToList(),
        };

        return new DayEndReportData(
            ordered[0].Opening.OpenedAt, ordered.Max(s => s.Closing.ClosedAt),
            ordered.Select(s => new DayEndShift(s.Opening.ClientId, s.Opening.CashierName ?? s.Opening.Cashier, s.Closing.ClosedByName ?? s.Closing.ClosedBy,
                !string.IsNullOrWhiteSpace(s.Opening.CounterName) ? s.Opening.CounterName : s.Opening.Counter, s.Opening.OpenedAt, s.Closing.ClosedAt, s.Closing.Modes)).ToList(),
            totals, ordered.Sum(s => s.DeliveriesPaid), R(ordered.Sum(s => s.DeliveriesPaidTotal)), deliveriesOut, deliveriesOutTotal);
    }

    /// <summary>When a Day End was missed: the date the report goes back to, if a shift closed before the day its last shift
    /// opened, or was left open for days. Null for one working day, including a shift past midnight and a Day End run the
    /// next morning.</summary>
    public static DateOnly? EarlierDate(DayEndReportData data, TimeSpan shopOffset)
    {
        DateOnly DateOf(DateTimeOffset at) => DateOnly.FromDateTime(at.ToOffset(shopOffset).DateTime);
        var lastDay = DateOf(data.Shifts[^1].OpenedAt);
        var earlier = data.Shifts.FirstOrDefault(s => DateOf(s.ClosedAt) < lastDay || DateOf(s.OpenedAt) < lastDay.AddDays(-1) || DateOf(s.ClosedAt) > DateOf(s.OpenedAt).AddDays(1));
        return earlier is null ? null : DateOf(earlier.OpenedAt);
    }
}
