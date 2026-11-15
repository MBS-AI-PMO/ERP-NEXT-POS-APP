using System.Globalization;
using TillPOS.Erp;
using TillPOS.Erp.Mapping;

namespace TillPOS.Sync.Customers;

/// <summary>Whether a credit sale may go on a customer's account. <see cref="Limit"/> is null when the customer has no credit
/// limit (any amount is allowed). <see cref="Outstanding"/> is what they owe now, including this till's credit bills not
/// uploaded yet.</summary>
public sealed record CreditDecision(bool Allowed, decimal? Limit, decimal Outstanding, string Message);

/// <summary>Reads a customer's credit limit (Customer → Credit Limits, for the company) and what they owe (unpaid Sales Invoices)
/// from ERPNext. Refuses when the bill would take them over the limit, as ERPNext itself would on submit.</summary>
public sealed class CustomerCreditChecker(IErpClient erp)
{
    public async Task<CreditDecision> CheckAsync(string customer, string company, decimal amount, decimal notUploadedYet, CancellationToken ct = default)
    {
        var doc = await erp.GetDocAsync("Customer", customer, ct);
        var row = doc.Rows("credit_limits").FirstOrDefault(r => string.Equals(r.StrOrNull("company"), company, StringComparison.OrdinalIgnoreCase));
        var limit = row.ValueKind == System.Text.Json.JsonValueKind.Undefined ? 0m : row.Dec("credit_limit");
        if (limit <= 0m) return new CreditDecision(true, null, 0m, "No credit limit for this customer.");

        var unpaid = await erp.GetListAsync(new ListQuery("Sales Invoice", ["outstanding_amount"],
            [["customer", "=", customer], ["company", "=", company], ["docstatus", "=", 1]], "name asc", 0, 0), ct);
        var outstanding = Math.Round(unpaid.Sum(r => r.Dec("outstanding_amount")) + notUploadedYet, 2, MidpointRounding.ToEven);
        if (row.Bool("bypass_credit_limit_check"))
            return new CreditDecision(true, limit, outstanding, "The credit limit is not checked for this customer.");
        var after = outstanding + amount;
        return after <= limit
            ? new CreditDecision(true, limit, outstanding, string.Create(CultureInfo.InvariantCulture,
                $"Credit limit {limit:0.00}: owes {outstanding:0.00}, {limit - after:0.00} left after this bill."))
            : new CreditDecision(false, limit, outstanding, string.Create(CultureInfo.InvariantCulture,
                $"Over the credit limit: the limit is {limit:0.00}, the customer owes {outstanding:0.00}, and this bill is {amount:0.00}."));
    }
}
