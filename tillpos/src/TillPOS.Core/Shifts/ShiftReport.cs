using TillPOS.Core.Money;
using TillPOS.Core.Sales;
using TillPOS.Core.Security;

namespace TillPOS.Core.Shifts;

public enum ShiftEventKind { Hold, Recall, Reprint }

/// <summary>Something done during a shift that is counted on the shift report but is not a bill or an approval.</summary>
public sealed record ShiftEvent(string ShiftClientId, ShiftEventKind Kind, string Cashier, DateTimeOffset At);

/// <summary>A name with an amount (and a count where it has one): a payment mode, a department, a cashier.</summary>
public sealed record NamedAmount(string Name, decimal Amount, int Count = 0);

/// <summary>One cashier's bills in the shift: sales and returns taken, and what they took per payment mode (after change).</summary>
public sealed record CashierSales(string Cashier, int Bills, decimal Amount, IReadOnlyList<NamedAmount> Payments);

/// <summary>Counts of what was held, recalled and voided in the shift (from the hold/recall log and the supervisor approvals).</summary>
public sealed record ShiftActivity(
    int Holds,
    int Recalls,
    int HeldBillsDeleted,
    int ItemVoids,
    decimal ItemVoidAmount,
    int BillVoids,
    decimal BillVoidAmount,
    int NoSaleDrawerOpens,
    int ReturnsWithoutReceipt,
    int Reprints = 0);

/// <summary>The details of the end-of-shift report (beyond the blind-count table of <see cref="ShiftClosing"/>).
/// Amounts include VAT (prices are VAT-inclusive). Gross sales − line discount = sales; sales + returns + rounding = net sales.</summary>
public sealed record ShiftReportDetails(
    string? FirstBill,
    string? LastBill,
    int Sales,
    int Returns,
    decimal GrossSales,
    decimal LineDiscount,
    decimal SalesAmount,
    decimal ReturnsAmount,
    decimal Rounding,
    decimal NetSales,
    decimal Vat,
    decimal NetExclVat,
    IReadOnlyList<NamedAmount> Payments,
    IReadOnlyList<NamedAmount> Departments,
    IReadOnlyList<CashierSales> Cashiers,
    ShiftActivity Activity)
{
    public decimal AverageBill => Sales == 0 ? 0m : Math.Round(SalesAmount / Sales, 2, MidpointRounding.ToEven);

    /// <summary>Credit sales per customer (sales less returns of credit bills), biggest first; empty without any.</summary>
    public IReadOnlyList<NamedAmount> CreditCustomers { get; init; } = [];
}

public static class ShiftReport
{
    /// <summary>The payment line of credit sales (they are not in the drawer).</summary>
    public const string CreditPayment = "Credit (on account)";

    /// <param name="cashMode">The shift's cash payment mode (change given is taken off it).</param>
    /// <param name="departmentOf">The department of an item code (<see cref="Catalog.Departments.Of"/>).</param>
    public static ShiftReportDetails Build(ShiftOpening opening, ShiftClosing closing, IReadOnlyList<Receipt> receipts,
        IReadOnlyList<ApprovalRecord> approvals, IReadOnlyList<ShiftEvent> events, string cashMode, Func<string, string> departmentOf,
        MoneySettings money)
    {
        receipts = receipts.Where(r => r.ShiftClientId == opening.ClientId).OrderBy(r => r.CreatedAt).ThenBy(r => r.ClientId).ToList();
        approvals = approvals.Where(a => a.ShiftClientId == opening.ClientId).ToList();
        events = events.Where(e => e.ShiftClientId == opening.ClientId).ToList();
        decimal R(decimal v) => Rounder.Round(v, money);

        var sales = receipts.Where(r => r.Kind == ReceiptKind.Sale).ToList();
        var returns = receipts.Where(r => r.Kind == ReceiptKind.Return).ToList();
        var salesAmount = R(sales.Sum(r => r.GrandTotal));
        var returnsAmount = R(returns.Sum(r => r.GrandTotal));
        var discount = R(sales.SelectMany(r => r.Lines).Sum(l => Math.Max(0m, R(l.PriceListRate * l.Qty) - l.Amount)));
        // What each bill took beyond its grand total: the cash 0.25 rounding, or the few fils of a card-exact charge, so that
        // net sales equals the payments taken.
        var rounding = R(receipts.Sum(r => r.RoundingDifference));

        var departmentByItem = new Dictionary<string, string>();   // one catalog lookup per item, not per line
        var departments = receipts.SelectMany(r => r.Lines)
            .GroupBy(l => departmentByItem.TryGetValue(l.ItemCode, out var known) ? known : departmentByItem[l.ItemCode] = departmentOf(l.ItemCode))
            .Select(g => new NamedAmount(g.Key, R(g.Sum(l => l.Amount))))
            .Where(d => d.Amount != 0m)
            .OrderByDescending(d => d.Amount).ThenBy(d => d.Name, StringComparer.Ordinal)
            .ToList();

        var cashiers = receipts
            .GroupBy(r => string.IsNullOrWhiteSpace(r.CashierName) ? r.Cashier : r.CashierName!)
            .Select(g => new CashierSales(g.Key, g.Count(), R(g.Sum(r => r.GrandTotal + r.RoundingDifference)),
                WithCredit(Taken(g.ToList(), cashMode, R), g.Where(r => r.IsCredit).ToList(), R)))
            .OrderByDescending(c => c.Amount).ThenBy(c => c.Cashier, StringComparer.Ordinal)
            .ToList();

        int Count(ApprovalAction a) => approvals.Count(x => x.Action == a);
        decimal Sum(ApprovalAction a) => R(approvals.Where(x => x.Action == a).Sum(x => x.Amount));
        var activity = new ShiftActivity(
            events.Count(e => e.Kind == ShiftEventKind.Hold), events.Count(e => e.Kind == ShiftEventKind.Recall),
            Count(ApprovalAction.HeldBillDelete),
            Count(ApprovalAction.LineVoid), Sum(ApprovalAction.LineVoid),
            Count(ApprovalAction.BillVoid), Sum(ApprovalAction.BillVoid),
            Count(ApprovalAction.NoSaleDrawerOpen),
            Count(ApprovalAction.ReturnWithoutReceipt),
            events.Count(e => e.Kind == ShiftEventKind.Reprint));

        var credit = receipts.Where(r => r.IsCredit).ToList();
        var payments = closing.Modes.Select(m => new NamedAmount(m.ModeOfPayment, R(m.Expected - m.Opening))).ToList();
        if (credit.Count > 0) payments.Add(new NamedAmount(CreditPayment, R(credit.Sum(r => r.GrandTotal)), credit.Count(r => r.Kind == ReceiptKind.Sale)));
        var creditCustomers = credit
            .GroupBy(r => r.CustomerName ?? r.Customer ?? "")
            .Select(g => new NamedAmount(g.Key, R(g.Sum(r => r.GrandTotal)), g.Count(r => r.Kind == ReceiptKind.Sale)))
            .OrderByDescending(c => c.Amount).ThenBy(c => c.Name, StringComparer.Ordinal)
            .ToList();

        // The closing covers the till bills only (credit sales are Sales Invoices): their VAT and net are added here.
        return new ShiftReportDetails(
            receipts.FirstOrDefault()?.ClientId, receipts.LastOrDefault()?.ClientId, sales.Count, returns.Count,
            salesAmount + discount, discount, salesAmount, returnsAmount, rounding, salesAmount + returnsAmount + rounding,
            R(closing.TotalTaxes + credit.Sum(r => r.TotalTaxes)), R(closing.NetTotal + credit.Sum(r => r.NetTotal)),
            payments, departments, cashiers, activity)
        {
            CreditCustomers = creditCustomers,
        };
    }

    private static List<NamedAmount> WithCredit(List<NamedAmount> taken, IReadOnlyList<Receipt> credit, Func<decimal, decimal> round)
    {
        if (credit.Count > 0) taken.Add(new NamedAmount(CreditPayment, round(credit.Sum(r => r.GrandTotal)), credit.Count(r => r.Kind == ReceiptKind.Sale)));
        return taken;
    }

    /// <summary>What the bills took per payment mode: payments less the change handed back (from the cash mode).</summary>
    private static List<NamedAmount> Taken(IReadOnlyList<Receipt> bills, string cashMode, Func<decimal, decimal> round)
    {
        var modes = bills.SelectMany(r => r.Payments).Select(p => p.ModeOfPayment).Distinct().ToList();
        if (bills.Any(r => r.Change != 0m) && !modes.Contains(cashMode)) modes.Add(cashMode);
        return modes
            .Select(m => new NamedAmount(m, round(bills.SelectMany(r => r.Payments).Where(p => p.ModeOfPayment == m).Sum(p => p.Amount)
                - (m == cashMode ? bills.Sum(r => r.Change) : 0m))))
            .Where(p => p.Amount != 0m)
            .ToList();
    }
}
