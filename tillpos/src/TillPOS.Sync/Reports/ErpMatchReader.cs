using System.Globalization;
using TillPOS.Core.Reports;
using TillPOS.Erp;
using TillPOS.Erp.Mapping;

namespace TillPOS.Sync.Reports;

/// <summary>Reads the submitted and cancelled invoices ERPNext holds for this till (client request id starting "{till}-"),
/// POS Invoice and Sales Invoice, for a range of posting dates of at most <see cref="ErpMatch.MaxDays"/> days. Pages by name
/// (keyset: each page asks for names after the last one read), so ERPNext never scans a growing offset. Only lists; it never
/// writes.</summary>
public sealed class ErpMatchReader(IErpClient erp)
{
    public const int PageSize = 500;
    private static readonly string[] Fields =
        ["name", "posa_client_request_id", "posting_date", "docstatus", "grand_total", "status", "is_return", "change_amount"];
    private static readonly string[] Doctypes = ["POS Invoice", "Sales Invoice"];

    public async Task<IReadOnlyList<ErpBill>> ReadAsync(string till, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (ErpMatch.Days(from, to) > ErpMatch.MaxDays)
            throw new ArgumentException($"The ERPNext check covers up to {ErpMatch.MaxDays} days at a time.", nameof(to));
        var result = new List<ErpBill>();
        foreach (var doctype in Doctypes)
        {
            object[][] range =
            [
                ["posa_client_request_id", "like", till + "-%"],
                ["posting_date", "between", new[] { Iso(from), Iso(to) }],
                ["docstatus", "in", new[] { 1, 2 }],
            ];
            string? last = null;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                object[][] filters = last is null ? range : [.. range, ["name", ">", last]];
                var page = await erp.GetListAsync(new ListQuery(doctype, Fields, filters, "name asc", 0, PageSize), ct);
                foreach (var r in page)
                {
                    last = r.StrOrNull("name") ?? last;
                    if (r.StrOrNull("posa_client_request_id") is not { } clientId || r.Date("posting_date") is not { } date) continue;
                    result.Add(new ErpBill(clientId, doctype, date, r.Int("docstatus"), r.Dec("grand_total"),
                        r.StrOrNull("status") ?? "", r.Bool("is_return"), r.Dec("change_amount")));
                }
                if (page.Count < PageSize || last is null) break;
            }
        }
        return result;
    }

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
