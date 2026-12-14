using TillPOS.Core.Sales;

namespace TillPOS.Core.Reports;

/// <summary>Keeps the bills of a long report period small in memory. Each bill read for the Reports window is replaced by a copy
/// without what no report uses (barcodes, pricing rules, tax templates, UOM fallbacks, the ERPNext user, POS Profile and
/// warehouse), with its lists trimmed to size and its repeated texts (item codes and names, UOMs, payment modes, cashiers,
/// counters, shifts, customers) shared through one pool per load. Every figure the reports compute stays the same.</summary>
public sealed class ReportBills
{
    private readonly Dictionary<string, string> pool = new(StringComparer.Ordinal);

    private string Share(string text) => pool.TryGetValue(text, out var known) ? known : pool[text] = text;

    private string? ShareOrNull(string? text) => text is null ? null : Share(text);

    public Receipt Slim(Receipt r)
    {
        var lines = new ReceiptLine[r.Lines.Count];
        for (var i = 0; i < lines.Length; i++)
        {
            var l = r.Lines[i];
            lines[i] = new ReceiptLine(l.LineNo, Share(l.ItemCode), Share(l.ItemName), null, Share(l.Uom), l.ConversionFactor, l.Qty,
                l.PriceListRate, l.Rate, l.Amount, null, null, l.FromScaleLabel, null);
        }
        var payments = new ReceiptPayment[r.Payments.Count];
        for (var i = 0; i < payments.Length; i++)
            payments[i] = new ReceiptPayment(Share(r.Payments[i].ModeOfPayment), r.Payments[i].Amount);
        return r with
        {
            ShiftClientId = Share(r.ShiftClientId),
            Cashier = Share(r.Cashier),
            CashierName = ShareOrNull(r.CashierName),
            CounterName = ShareOrNull(r.CounterName),
            ApprovedBy = ShareOrNull(r.ApprovedBy),
            Customer = ShareOrNull(r.Customer),
            CustomerName = ShareOrNull(r.CustomerName),
            Lines = lines,
            Payments = payments,
            CashierUser = null,
            PosProfile = null,
            Warehouse = null,
        };
    }
}
