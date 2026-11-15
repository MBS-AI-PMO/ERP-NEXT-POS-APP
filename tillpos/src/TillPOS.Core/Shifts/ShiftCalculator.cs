using TillPOS.Core.Money;
using TillPOS.Core.Sales;

namespace TillPOS.Core.Shifts;

/// <summary>An open shift. Counter is the POS Profile of the counter it was opened at (shifts saved before counters existed
/// read as "" = the default counter). CounterName, CashMode and CardMode are that counter's label and payment modes when the
/// shift was opened: the shift keeps them even if the counter is edited in the settings while it is open. Older shifts read
/// them as null / "" and fall back (<see cref="CounterSettings.ForShift"/>).</summary>
public sealed record ShiftOpening(string ClientId, string Cashier, string Counter, DateTimeOffset OpenedAt, IReadOnlyList<ReceiptPayment> OpeningAmounts)
{
    private readonly string cashMode = "";
    private readonly string cardMode = "";

    public string Counter { get; init; } = Counter ?? "";
    public string? CounterName { get; init; }
    public string CashMode { get => cashMode; init => cashMode = value ?? ""; }
    public string CardMode { get => cardMode; init => cardMode = value ?? ""; }

    /// <summary>The name and ERPNext user of the cashier who opened the shift (<see cref="Cashier"/> is their POS Cashier id);
    /// null on shifts opened before 1.2.0.</summary>
    public string? CashierName { get; init; }
    public string? CashierUser { get; init; }
}

public sealed record ShiftModeSummary(string ModeOfPayment, decimal Opening, decimal Expected, decimal Counted, decimal Difference);

public sealed record ShiftClosing(
    string ShiftClientId,
    DateTimeOffset ClosedAt,
    IReadOnlyList<ShiftModeSummary> Modes,
    int Sales,
    int Returns,
    decimal GrandTotal,
    decimal NetTotal,
    decimal TotalTaxes)
{
    /// <summary>The cashier who closed the shift: POS Cashier id, name and ERPNext user; null on shifts closed before 1.2.0.</summary>
    public string? ClosedBy { get; init; }
    public string? ClosedByName { get; init; }
    public string? ClosedByUser { get; init; }
}

/// <summary>Blind count: the cashier enters counted amounts first; expected amounts and differences are worked out here
/// (expected = opening + payments taken − change given; refunds are negative payments).</summary>
public static class ShiftCalculator
{
    public static ShiftClosing Close(ShiftOpening opening, IReadOnlyList<Receipt> receipts, IReadOnlyDictionary<string, decimal> counted,
        TenderModes modes, DateTimeOffset closedAt, MoneySettings money)
    {
        // Credit sales go on the customer's account as Sales Invoices: not in the drawer, not in the POS Closing Shift.
        receipts = receipts.Where(r => r.ShiftClientId == opening.ClientId && !r.IsCredit).ToList();
        var names = new List<string> { modes.Cash, modes.Card };
        foreach (var name in opening.OpeningAmounts.Select(p => p.ModeOfPayment)
                     .Concat(receipts.SelectMany(r => r.Payments).Select(p => p.ModeOfPayment))
                     .Concat(counted.Keys))
            if (!names.Contains(name)) names.Add(name);

        var summaries = names.Select(name =>
        {
            var start = opening.OpeningAmounts.Where(p => p.ModeOfPayment == name).Sum(p => p.Amount);
            var taken = receipts.SelectMany(r => r.Payments).Where(p => p.ModeOfPayment == name).Sum(p => p.Amount);
            var change = name == modes.Cash ? receipts.Sum(r => r.Change) : 0m;
            var expected = Rounder.Round(start + taken - change, money);
            var count = counted.TryGetValue(name, out var c) ? Rounder.Round(c, money) : 0m;
            return new ShiftModeSummary(name, start, expected, count, Rounder.Round(count - expected, money));
        }).ToList();

        return new ShiftClosing(opening.ClientId, closedAt, summaries,
            receipts.Count(r => r.Kind == ReceiptKind.Sale), receipts.Count(r => r.Kind == ReceiptKind.Return),
            Rounder.Round(receipts.Sum(r => r.GrandTotal), money), Rounder.Round(receipts.Sum(r => r.NetTotal), money),
            Rounder.Round(receipts.Sum(r => r.TotalTaxes), money));
    }
}
