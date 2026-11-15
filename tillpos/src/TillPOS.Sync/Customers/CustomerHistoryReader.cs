using System.Globalization;
using TillPOS.Core.Customers;
using TillPOS.Erp;
using TillPOS.Erp.Mapping;

namespace TillPOS.Sync.Customers;

/// <summary>A customer's purchases as ERPNext has them: till bills (POS Invoice) and invoices made in ERPNext (Sales Invoice,
/// leaving out the consolidated ones that only sum up POS Invoices). An invoice with an outstanding amount is on credit.</summary>
public sealed class CustomerHistoryReader(IErpClient erp)
{
    /// <summary>The most bills read per kind; a customer with more is counted up to this.</summary>
    public const int MaxBills = 5000;
    private static readonly string[] Fields = ["name", "posting_date", "grand_total", "outstanding_amount", "is_return"];

    public async Task<CustomerHistory> ReadAsync(string customer, CancellationToken ct = default)
    {
        var sales = await erp.GetListAsync(new ListQuery("Sales Invoice", Fields,
            [["customer", "=", customer], ["docstatus", "=", 1], ["is_consolidated", "=", 0]], "posting_date desc", 0, MaxBills), ct);
        var pos = await erp.GetListAsync(new ListQuery("POS Invoice", Fields,
            [["customer", "=", customer], ["docstatus", "=", 1]], "posting_date desc", 0, MaxBills), ct);
        return CustomerHistory.Of(sales.Concat(pos).Select(r => new CustomerBill(r.Str("name"),
            r.Date("posting_date") ?? DateOnly.MinValue, Round(r.Dec("grand_total")), Round(r.Dec("outstanding_amount")), r.Bool("is_return"))));
    }

    private static decimal Round(decimal v) => Math.Round(v, 2, MidpointRounding.ToEven);

    /// <summary>A short reason ERPNext could not be asked, for the screen.</summary>
    public static string Why(Exception ex) => ex switch
    {
        ErpException { StatusCode: 403 } or ErpException { ExcType: "PermissionError" } => "this till's ERPNext login may not read invoices",
        OperationCanceledException or TimeoutException => "ERPNext did not answer in time",
        _ => "ERPNext could not be reached",
    };

    internal static string Money(decimal v) => v.ToString("0.00", CultureInfo.InvariantCulture);
}
