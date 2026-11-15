using System.Text;

namespace TillPOS.Core.Customers;

/// <summary>An ERPNext customer as the till knows it. <see cref="Id"/> is the Customer's name in ERPNext (what the invoice
/// carries); <see cref="MemberNo"/> is the loyalty member number shown as a barcode / QR in the app, when the customer has one.</summary>
public sealed record TillCustomer(string Id, string Name, string? Mobile = null, string? MemberNo = null, string? Group = null);

/// <summary>The till's copy of the customer list.</summary>
public interface ICustomerDirectory
{
    TillCustomer? Find(string id);
    TillCustomer? FindByMemberNo(string memberNo);

    /// <summary>By name (any part), phone (any local format, or its last digits) or member number.</summary>
    IReadOnlyList<TillCustomer> Search(string text, int limit = 30);
}

/// <summary>One bill of a customer: a till bill or an ERPNext invoice. <see cref="Unpaid"/> above zero = on credit.</summary>
public sealed record CustomerBill(string Number, DateOnly Date, decimal Amount, decimal Unpaid, bool IsReturn);

/// <summary>What a customer has bought. <see cref="FromThisTillOnly"/>: ERPNext could not be asked (offline), so only this
/// till's bills are counted.</summary>
public sealed record CustomerHistory(int Bills, decimal Total, decimal Unpaid, DateOnly? LastPurchase, IReadOnlyList<CustomerBill> Recent,
    bool FromThisTillOnly = false)
{
    public decimal Paid => Total - Unpaid;

    /// <summary>Totals over the given bills, newest first in <see cref="Recent"/> (at most <paramref name="recent"/>).</summary>
    public static CustomerHistory Of(IEnumerable<CustomerBill> bills, int recent = 15, bool fromThisTillOnly = false)
    {
        var list = bills.OrderByDescending(b => b.Date).ThenByDescending(b => b.Number, StringComparer.Ordinal).ToList();
        return new CustomerHistory(list.Count, list.Sum(b => b.Amount), list.Sum(b => b.Unpaid), list.Count == 0 ? null : list[0].Date,
            list.Take(recent).ToList(), fromThisTillOnly);
    }
}

public static class CustomerCodes
{
    /// <summary>The loyalty app's member number: "AAM" and 8 digits (any case, spaces around ignored).</summary>
    public static bool IsMemberCode(string code)
    {
        var c = code.Trim();
        return c.Length == 11 && c.StartsWith("AAM", StringComparison.OrdinalIgnoreCase) && c[3..].All(char.IsAsciiDigit);
    }

    /// <summary>ASCII digits only; Arabic-Indic and Persian digits count as digits.</summary>
    public static string Digits(string text)
    {
        var sb = new StringBuilder();
        foreach (var ch in text)
        {
            if (ch is >= '0' and <= '9') sb.Append(ch);
            else if (ch is >= '٠' and <= '٩') sb.Append((char)('0' + (ch - '٠')));
            else if (ch is >= '۰' and <= '۹') sb.Append((char)('0' + (ch - '۰')));
        }
        return sb.ToString();
    }

    /// <summary>The phone's national digits without the country code or leading 0 ("+971 50 123 4567", "050-123-4567",
    /// "00971501234567" → "501234567"), the form the till stores and searches by. Empty when there are no digits.</summary>
    public static string NationalDigits(string text)
    {
        var d = Digits(text);
        if (d.StartsWith("00971", StringComparison.Ordinal)) d = d[5..];
        else if (d.StartsWith("971", StringComparison.Ordinal) && d.Length > 9) d = d[3..];
        return d.TrimStart('0');
    }
}
