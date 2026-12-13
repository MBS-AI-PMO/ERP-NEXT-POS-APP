using System.Globalization;
using TillPOS.Core.Money;
using TillPOS.Core.Sales;
using TillPOS.Core.Security;
using TillPOS.Core.Shifts;

namespace TillPOS.Core.Reports;

/// <summary>The Reports window's figures, worked out from the till's own stored bills (read-only). The per-bill arithmetic is
/// the shift (Z) report's (<see cref="ShiftReport"/>): sales, returns, offers, rounding, VAT, credit, and cash after change.</summary>
public static class SalesReports
{
    /// <summary>The shop's time zone (UAE, the ERPNext site's), which decides a bill's day.</summary>
    private static readonly TimeSpan ShopOffset = TimeSpan.FromHours(4);

    /// <summary>The shop-time calendar date of a moment.</summary>
    public static DateOnly DayOf(DateTimeOffset at) => DateOnly.FromDateTime(at.ToOffset(ShopOffset).DateTime);

    /// <summary>The first day of the day, week (Monday) or month a day is in.</summary>
    public static DateOnly PeriodStart(DateOnly day, ReportGrouping g) => g switch
    {
        ReportGrouping.Week => day.AddDays(-(((int)day.DayOfWeek + 6) % 7)),
        ReportGrouping.Month => new DateOnly(day.Year, day.Month, 1),
        _ => day,
    };

    public static string PeriodLabel(DateOnly start, ReportGrouping g) => g switch
    {
        ReportGrouping.Week => "Week of " + start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        ReportGrouping.Month => start.ToString("yyyy-MM", CultureInfo.InvariantCulture),
        _ => start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
    };

    /// <summary>The last day of the period that starts on <paramref name="start"/>.</summary>
    private static DateOnly PeriodEnd(DateOnly start, ReportGrouping g) => g switch
    {
        ReportGrouping.Week => start.AddDays(6),
        ReportGrouping.Month => start.AddMonths(1).AddDays(-1),
        _ => start,
    };

    /// <summary>The moment a shop day starts.</summary>
    private static DateTimeOffset StartOf(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue), ShopOffset);

    /// <summary>The cashier a bill is reported under: their name, or their id on older bills (as the shift report).</summary>
    private static string CashierOf(Receipt r) => string.IsNullOrWhiteSpace(r.CashierName) ? r.Cashier : r.CashierName!;

    /// <summary>A bill's money by payment type: cash rows less the change handed back, card rows, and credit (the grand total of a
    /// credit bill). A bill with both cash and card rows is split: its parts are also given as SplitCash / SplitCard.</summary>
    public static PaymentSplit Money(Receipt r, Func<string, bool> isCash, Func<string, bool> isCard)
    {
        var hasCash = r.Payments.Any(p => isCash(p.ModeOfPayment));
        var hasCard = r.Payments.Any(p => isCard(p.ModeOfPayment));
        var cash = r.Payments.Where(p => isCash(p.ModeOfPayment)).Sum(p => p.Amount) - r.Change;
        var card = r.Payments.Where(p => isCard(p.ModeOfPayment)).Sum(p => p.Amount);
        var split = hasCash && hasCard;
        return new PaymentSplit(cash, card, split ? cash : 0m, split ? card : 0m, r.IsCredit ? r.GrandTotal : 0m);
    }

    private static PaymentSplit Sum(IEnumerable<Receipt> bills, Func<string, bool> isCash, Func<string, bool> isCard, Func<decimal, decimal> round)
    {
        decimal cash = 0m, card = 0m, splitCash = 0m, splitCard = 0m, credit = 0m;
        foreach (var r in bills)
        {
            var m = Money(r, isCash, isCard);
            cash += m.CashKept;
            card += m.Card;
            splitCash += m.SplitCash;
            splitCard += m.SplitCard;
            credit += m.Credit;
        }
        return new PaymentSplit(round(cash), round(card), round(splitCash), round(splitCard), round(credit));
    }

    private static bool Matches(Receipt r, PaymentFilter payment, Func<string, bool> isCash, Func<string, bool> isCard)
    {
        if (payment == PaymentFilter.All) return true;
        if (payment == PaymentFilter.Credit) return r.IsCredit;
        var hasCash = r.Payments.Any(p => isCash(p.ModeOfPayment));
        var hasCard = r.Payments.Any(p => isCard(p.ModeOfPayment));
        return payment switch
        {
            PaymentFilter.Cash => hasCash && !r.IsCredit,
            PaymentFilter.Card => hasCard && !r.IsCredit,
            PaymentFilter.Split => hasCash && hasCard,
            _ => true,
        };
    }

    /// <summary>The bills the filter keeps, in their order: shop day in From..To, the cashier, the counter and the payment type.</summary>
    public static IReadOnlyList<Receipt> Apply(IEnumerable<Receipt> bills, ReportFilter f, Func<string, bool> isCash, Func<string, bool> isCard) =>
        bills.Where(r =>
            {
                var day = DayOf(r.CreatedAt);
                return day >= f.From && day <= f.To
                    && (f.Cashier is null || string.Equals(CashierOf(r), f.Cashier, StringComparison.Ordinal))
                    && (f.Counter is null || string.Equals(r.CounterName, f.Counter, StringComparison.Ordinal))
                    && Matches(r, f.Payment, isCash, isCard);
            })
            .ToList();

    /// <summary>The totals of the bills, computed as <see cref="ShiftReport.Build"/> does for a shift's bills.</summary>
    public static ReportSummary Summarize(IReadOnlyList<Receipt> bills, MoneySettings money, Func<string, bool> isCash, Func<string, bool> isCard)
    {
        decimal R(decimal v) => Rounder.Round(v, money);
        var sales = bills.Where(r => r.Kind == ReceiptKind.Sale).ToList();
        var returns = bills.Where(r => r.Kind == ReceiptKind.Return).ToList();
        var salesAmount = R(sales.Sum(r => r.GrandTotal));
        var returnsAmount = R(returns.Sum(r => r.GrandTotal));
        var discount = R(sales.SelectMany(r => r.Lines).Sum(l => Math.Max(0m, R(l.PriceListRate * l.Qty) - l.Amount)));
        var rounding = R(bills.Sum(r => r.RoundingDifference));
        return new ReportSummary(sales.Count, returns.Count, salesAmount + discount, discount, salesAmount, returnsAmount, rounding,
            salesAmount + returnsAmount + rounding, R(bills.Sum(r => r.TotalTaxes)), R(bills.Sum(r => r.NetTotal)), Sum(bills, isCash, isCard, R));
    }

    /// <summary>The summary per day, week or month (by shop day), oldest first; periods without bills are left out.</summary>
    public static IReadOnlyList<PeriodRow> ByPeriod(IReadOnlyList<Receipt> bills, MoneySettings money, Func<string, bool> isCash,
        Func<string, bool> isCard, ReportGrouping grouping) =>
        bills.GroupBy(r => PeriodStart(DayOf(r.CreatedAt), grouping))
            .OrderBy(g => g.Key)
            .Select(g => new PeriodRow(PeriodLabel(g.Key, grouping), g.Key, Summarize(g.ToList(), money, isCash, isCard)))
            .ToList();

    /// <summary>Sales by type, one row per period of the filter's range (grouped by its grouping, every period listed). The bills
    /// are filtered with <see cref="Apply"/>; the deliveries with the filter's cashier and counter (they have no payment type).
    /// Each period is cut to the range: deliveries are made (created), paid (the paid bill's day) or cancelled (closed) in it, and
    /// unpaid at its end when made by then and still open, or paid or cancelled after it.</summary>
    public static IReadOnlyList<TypeRow> ByType(IReadOnlyList<Receipt> bills, IReadOnlyList<Delivery> deliveries, ReportFilter f,
        MoneySettings money, Func<string, bool> isCash, Func<string, bool> isCard)
    {
        decimal R(decimal v) => Rounder.Round(v, money);
        var kept = Apply(bills, f, isCash, isCard);
        var orders = deliveries
            .Where(d => (f.Cashier is null || string.Equals(string.IsNullOrWhiteSpace(d.CashierName) ? d.Cashier : d.CashierName, f.Cashier, StringComparison.Ordinal))
                && (f.Counter is null || string.Equals(d.CounterName, f.Counter, StringComparison.Ordinal)))
            .ToList();

        var rows = new List<TypeRow>();
        for (var start = PeriodStart(f.From, f.Grouping); start <= f.To; start = PeriodEnd(start, f.Grouping).AddDays(1))
        {
            var from = start < f.From ? f.From : start;
            var last = PeriodEnd(start, f.Grouping);
            if (last > f.To) last = f.To;
            var since = StartOf(from);
            var until = StartOf(last.AddDays(1));   // the period's end: up to and including its last day, shop time
            bool In(DateTimeOffset at) => at >= since && at < until;

            var period = kept.Where(r => In(r.CreatedAt)).ToList();
            var counter = period.Where(r => r.Kind == ReceiptKind.Sale && !r.IsCredit && !r.IsDelivery).ToList();
            var paid = period.Where(r => r.Kind == ReceiptKind.Sale && !r.IsCredit && r.IsDelivery).ToList();
            var credit = period.Where(r => r.Kind == ReceiptKind.Sale && r.IsCredit).ToList();
            var creditReturns = period.Where(r => r.Kind == ReceiptKind.Return && r.IsCredit).ToList();
            var returns = period.Where(r => r.Kind == ReceiptKind.Return && !r.IsCredit).ToList();
            var made = orders.Where(d => In(d.CreatedAt)).ToList();
            var cancelled = orders.Where(d => d.Status == DeliveryStatus.Cancelled && d.ClosedAt is { } c && In(c)).ToList();
            var unpaid = orders.Where(d => d.CreatedAt < until
                && (d.Status == DeliveryStatus.Open || (d.ClosedAt is { } c && c >= until))).ToList();

            rows.Add(new TypeRow(PeriodLabel(start, f.Grouping), start,
                counter.Count, R(counter.Sum(r => r.GrandTotal)),
                made.Count, R(made.Sum(d => d.Bill.GrandTotal)),
                paid.Count, R(paid.Sum(r => r.GrandTotal)),
                unpaid.Count, R(unpaid.Sum(d => d.Bill.GrandTotal)),
                cancelled.Count, R(cancelled.Sum(d => d.Bill.GrandTotal)),
                credit.Count, R(credit.Sum(r => r.GrandTotal)), R(creditReturns.Sum(r => r.GrandTotal)),
                returns.Count, R(returns.Sum(r => r.GrandTotal)),
                Sum(period, isCash, isCard, R)));
        }
        return rows;
    }

    /// <summary>Per cashier: bills (sales and returns), net taken (grand totals and rounding, as the shift report) and money;
    /// biggest first.</summary>
    public static IReadOnlyList<CashierRow> ByCashier(IReadOnlyList<Receipt> bills, MoneySettings money, Func<string, bool> isCash,
        Func<string, bool> isCard)
    {
        decimal R(decimal v) => Rounder.Round(v, money);
        return bills.GroupBy(CashierOf)
            .Select(g => new CashierRow(g.Key, g.Count(), R(g.Sum(r => r.GrandTotal + r.RoundingDifference)), Sum(g, isCash, isCard, R)))
            .OrderByDescending(c => c.Net).ThenBy(c => c.Cashier, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Per item and UOM: quantity sold, quantity returned (positive), net quantity and amount (sales less returns);
    /// biggest amount first.</summary>
    public static IReadOnlyList<ItemRow> ItemMovement(IReadOnlyList<Receipt> bills, Func<string, string> departmentOf, MoneySettings money)
    {
        decimal R(decimal v) => Rounder.Round(v, money);
        var departmentByItem = new Dictionary<string, string>();   // one catalog lookup per item, not per line
        string Department(string code) => departmentByItem.TryGetValue(code, out var known) ? known : departmentByItem[code] = departmentOf(code);
        return bills
            .SelectMany(r => r.Lines.Select(l => (r.Kind, Line: l)))
            .GroupBy(x => (x.Line.ItemCode, x.Line.Uom))
            .Select(g =>
            {
                var sold = g.Where(x => x.Kind == ReceiptKind.Sale).Sum(x => x.Line.Qty);
                var returned = -g.Where(x => x.Kind == ReceiptKind.Return).Sum(x => x.Line.Qty);
                return new ItemRow(g.Key.ItemCode, g.First().Line.ItemName, Department(g.Key.ItemCode), g.Key.Uom, sold, returned,
                    sold - returned, R(g.Sum(x => x.Line.Amount)));
            })
            .OrderByDescending(i => i.Amount).ThenBy(i => i.ItemCode, StringComparer.Ordinal).ThenBy(i => i.Uom, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Per department: the number of bills with its items and their line amounts (sales less returns); biggest first.</summary>
    public static IReadOnlyList<NamedTotal> Departments(IReadOnlyList<Receipt> bills, Func<string, string> departmentOf, MoneySettings money)
    {
        decimal R(decimal v) => Rounder.Round(v, money);
        var departmentByItem = new Dictionary<string, string>();
        string Department(string code) => departmentByItem.TryGetValue(code, out var known) ? known : departmentByItem[code] = departmentOf(code);
        return bills
            .SelectMany(r => r.Lines.Select(l => (r.ClientId, Line: l)))
            .GroupBy(x => Department(x.Line.ItemCode))
            .Select(g => new NamedTotal(g.Key, g.Select(x => x.ClientId).Distinct().Count(), R(g.Sum(x => x.Line.Amount))))
            .OrderByDescending(d => d.Amount).ThenBy(d => d.Name, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Per credit customer: credit sales less credit returns, and the count of credit sales (as the shift report).</summary>
    public static IReadOnlyList<NamedTotal> CreditCustomers(IReadOnlyList<Receipt> bills, MoneySettings money)
    {
        decimal R(decimal v) => Rounder.Round(v, money);
        return bills.Where(r => r.IsCredit)
            .GroupBy(r => r.CustomerName ?? r.Customer ?? "")
            .Select(g => new NamedTotal(g.Key, g.Count(r => r.Kind == ReceiptKind.Sale), R(g.Sum(r => r.GrandTotal))))
            .OrderByDescending(c => c.Amount).ThenBy(c => c.Name, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The shifts with their cash and card figures exactly as stored at closing (summed over the cash modes and the card
    /// modes); an open shift has zeros and a null ClosedAt. In the order given.</summary>
    public static IReadOnlyList<ShiftRow> Shifts(IReadOnlyList<(ShiftOpening Opening, ShiftClosing? Closing)> shifts, Func<string, bool> isCash,
        Func<string, bool> isCard) =>
        shifts.Select(s =>
        {
            var modes = s.Closing?.Modes ?? [];
            var cash = modes.Where(m => isCash(m.ModeOfPayment)).ToList();
            var card = modes.Where(m => isCard(m.ModeOfPayment)).ToList();
            return new ShiftRow(s.Opening.ClientId,
                string.IsNullOrWhiteSpace(s.Opening.CounterName) ? s.Opening.Counter : s.Opening.CounterName!,
                string.IsNullOrWhiteSpace(s.Opening.CashierName) ? s.Opening.Cashier : s.Opening.CashierName!,
                s.Opening.OpenedAt, s.Closing?.ClosedAt,
                cash.Sum(m => m.Expected), cash.Sum(m => m.Counted), cash.Sum(m => m.Difference),
                card.Sum(m => m.Expected), card.Sum(m => m.Counted), card.Sum(m => m.Difference));
        }).ToList();

    /// <summary>Approvals (by action name), holds, recalls and reprints, and return bills with their reason; newest first.</summary>
    public static IReadOnlyList<ActivityRow> Activity(IReadOnlyList<ApprovalRecord> approvals, IReadOnlyList<ShiftEvent> events, IReadOnlyList<Receipt> returns) =>
        approvals.Select(a => new ActivityRow(a.At, a.Action.ToString(), a.CashierId, a.SupervisorId, a.ReceiptClientId, a.ItemCode, a.Amount, a.Reason))
            .Concat(events.Select(e => new ActivityRow(e.At, e.Kind.ToString(), e.Cashier, null, null, null, 0m, null)))
            .Concat(returns.Where(r => r.Kind == ReceiptKind.Return)
                .Select(r => new ActivityRow(r.CreatedAt, "Return", CashierOf(r), r.ApprovedBy, r.ClientId, null, r.GrandTotal, r.Reason)))
            .OrderByDescending(a => a.At)
            .ToList();
}
