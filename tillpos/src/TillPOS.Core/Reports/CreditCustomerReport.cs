using TillPOS.Core.Money;
using TillPOS.Core.Sales;

namespace TillPOS.Core.Reports;

/// <summary>A credit customer's credit sales (count and amount), credit returns (negative, as the bills store them) and the net
/// left on account (sales plus returns).</summary>
public sealed record CreditCustomerRow(string Name, int SalesCount, decimal Sales, decimal Returns, decimal Net);

/// <summary>The Credit customers tab: credit sales and credit returns per customer (read-only, from the till's own bills).</summary>
public static class CreditCustomerReport
{
    /// <summary>Per credit customer (name, else id): credit sales and credit returns kept apart, and their net; biggest net first.
    /// Bills that are not on credit are ignored.</summary>
    public static IReadOnlyList<CreditCustomerRow> Rows(IReadOnlyList<Receipt> bills, MoneySettings money)
    {
        decimal R(decimal v) => Rounder.Round(v, money);
        return bills.Where(r => r.IsCredit)
            .GroupBy(r => r.CustomerName ?? r.Customer ?? "")
            .Select(g =>
            {
                var sales = g.Where(r => r.Kind == ReceiptKind.Sale).ToList();
                var salesAmount = R(sales.Sum(r => r.GrandTotal));
                var returns = R(g.Where(r => r.Kind == ReceiptKind.Return).Sum(r => r.GrandTotal));
                return new CreditCustomerRow(g.Key, sales.Count, salesAmount, returns, salesAmount + returns);
            })
            .OrderByDescending(c => c.Net).ThenBy(c => c.Name, StringComparer.Ordinal)
            .ToList();
    }
}
