using TillPOS.Core.Sales;

namespace TillPOS.Core.Reports;

/// <summary>An invoice ERPNext holds for this till (POS Invoice or Sales Invoice), as read by the match report.
/// <paramref name="DocStatus"/> 1 = submitted, 2 = cancelled; <paramref name="GrandTotal"/> is before cash rounding.</summary>
public sealed record ErpBill(string ClientId, string Doctype, DateOnly PostingDate, int DocStatus, decimal GrandTotal,
    string Status, bool IsReturn, decimal ChangeAmount);

/// <summary>One day of the till-versus-ERPNext comparison. <paramref name="LostChange"/> counts the bills whose change ERPNext did
/// not record (any bill with change, not only split bills). <paramref name="TillRounding"/> is the till's cash rounding that day
/// (the sum of its bills' RoundingDifference): the totals are before rounding, so it is shown on its own.</summary>
public sealed record MatchRow(DateOnly Day, int TillBills, decimal TillTotal, int ErpBills, decimal ErpTotal, int NotInErp,
    int NotConsolidated, int LostChange, int ErpOnly, int CancelledInErp, decimal Difference, decimal TillRounding = 0m);

/// <summary>Compares the till's own bills with what ERPNext holds for this till, day by day (read-only figures).
/// A till bill is placed on its shop-time (UTC+4) day and an ERPNext bill on its PostingDate. When a bill's ERPNext copy has a
/// different posting day (e.g. synced after midnight), the two days show opposite differences and no flag is raised: the bill
/// is matched by client id, so it is not counted as missing or unknown. Returns are never "not consolidated".</summary>
public static class ErpMatch
{
    private const int Cancelled = 2;

    /// <summary>The longest period one ERPNext check may cover (days, both ends included), so a check never pages through a
    /// year of production invoices.</summary>
    public const int MaxDays = 62;

    /// <summary>The number of days from <paramref name="from"/> to <paramref name="to"/>, both included.</summary>
    public static int Days(DateOnly from, DateOnly to) => to.DayNumber - from.DayNumber + 1;

    public static IReadOnlyList<MatchRow> Compare(IReadOnlyList<Receipt> tillBills, IReadOnlyList<ErpBill> erpBills)
    {
        var live = erpBills.Where(b => b.DocStatus != Cancelled).ToList();
        var liveById = live.ToLookup(b => b.ClientId, StringComparer.Ordinal);
        var cancelledIds = erpBills.Where(b => b.DocStatus == Cancelled).Select(b => b.ClientId).ToHashSet(StringComparer.Ordinal);
        var tillIds = tillBills.Select(b => b.ClientId).ToHashSet(StringComparer.Ordinal);

        var days = new SortedDictionary<DateOnly, Counts>();
        Counts Of(DateOnly day) => days.TryGetValue(day, out var c) ? c : days[day] = new Counts();

        foreach (var bill in tillBills)
        {
            var c = Of(SalesReports.DayOf(bill.CreatedAt));
            c.TillBills++;
            c.TillTotal += bill.GrandTotal;
            c.TillRounding += bill.RoundingDifference;
            var copies = liveById[bill.ClientId].ToList();
            if (copies.Count == 0)
            {
                if (cancelledIds.Contains(bill.ClientId)) c.CancelledInErp++;
                else c.NotInErp++;
                continue;
            }
            if (copies.Any(x => x.Doctype == "POS Invoice" && !x.IsReturn && x.Status == "Paid")) c.NotConsolidated++;
            if (bill.Change > 0m && copies.Any(x => x.ChangeAmount == 0m)) c.LostChange++;
        }

        foreach (var bill in live)
        {
            var c = Of(bill.PostingDate);
            c.ErpBills++;
            c.ErpTotal += bill.GrandTotal;
            if (!tillIds.Contains(bill.ClientId)) c.ErpOnly++;
        }

        return days.Select(d => new MatchRow(d.Key, d.Value.TillBills, d.Value.TillTotal, d.Value.ErpBills, d.Value.ErpTotal,
            d.Value.NotInErp, d.Value.NotConsolidated, d.Value.LostChange, d.Value.ErpOnly, d.Value.CancelledInErp,
            d.Value.ErpTotal - d.Value.TillTotal, d.Value.TillRounding)).ToList();
    }

    private sealed class Counts
    {
        public int TillBills, ErpBills, NotInErp, NotConsolidated, LostChange, ErpOnly, CancelledInErp;
        public decimal TillTotal, ErpTotal, TillRounding;
    }
}
