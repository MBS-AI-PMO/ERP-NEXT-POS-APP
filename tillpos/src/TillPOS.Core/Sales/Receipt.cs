using System.Globalization;

namespace TillPOS.Core.Sales;

public enum ReceiptKind { Sale, Return }

public sealed record ReceiptLine(
    int LineNo,
    string ItemCode,
    string ItemName,
    string? Barcode,
    string Uom,
    decimal ConversionFactor,
    decimal Qty,
    decimal PriceListRate,
    decimal Rate,
    decimal Amount,
    string? PricingRule,
    string? ItemTaxTemplate,
    bool FromScaleLabel,
    string? UomFallbackFrom);

public sealed record ReceiptPayment(string ModeOfPayment, decimal Amount);

/// <summary>A completed bill (sale or return) as stored on the till and later uploaded.
/// Cash payment rows hold the cash tendered; Change is what was handed back (ERPNext/POS Awesome convention).</summary>
public sealed record Receipt(
    string ClientId,
    ReceiptKind Kind,
    string? ReturnAgainst,
    string ShiftClientId,
    string Cashier,
    DateTimeOffset CreatedAt,
    IReadOnlyList<ReceiptLine> Lines,
    decimal Total,
    decimal NetTotal,
    decimal TotalTaxes,
    decimal GrandTotal,
    bool UsesErpRoundedTotal,
    decimal RoundedTotal,
    decimal RoundingAdjustment,
    IReadOnlyList<ReceiptPayment> Payments,
    decimal Change,
    decimal RoundingDifference,
    string? ApprovedBy)
{
    /// <summary>The cashier's ERPNext user (uploaded as posa_cashier).</summary>
    public string? CashierUser { get; init; }
    /// <summary>The cashier's display name printed on the receipt; older receipts fall back to <see cref="Cashier"/>.</summary>
    public string? CashierName { get; init; }
    /// <summary>Why the items were returned (returns only).</summary>
    public string? Reason { get; init; }
    /// <summary>The counter (its label) the bill was taken at, printed under the till; null on bills from before counters.</summary>
    public string? CounterName { get; init; }

    /// <summary>The POS Profile, warehouse and "Disable Rounded Total" in force when the bill was taken (the upload sends
    /// these); null on bills from before they were saved, which then use the shift's counter.</summary>
    public string? PosProfile { get; init; }

    public string? Warehouse { get; init; }

    public bool? DisableRoundedTotal { get; init; }

    /// <summary>A card-only sale taken with rounding on: the card is charged the exact grand total, but the invoice still goes to
    /// ERPNext with its rounded total (<see cref="RoundedTotal"/> / <see cref="RoundingAdjustment"/> hold it; the customer sees
    /// no rounding), because POS Awesome's consolidation at closing only balances when every bill of the shift is rounded. The
    /// few fils between the two go in a "Rounding" payment row (rounded total above the card amount) or are booked as change
    /// (below), as POS Awesome does with an exact card amount.</summary>
    public bool ExactCardOnRoundedTotal { get; init; }

    /// <summary>A delivery bill: the unpaid bill stored with a delivery (no payments), or the sale it became once paid (it keeps
    /// the delivery's number). The paid invoice prints "DELIVERY - PAID".</summary>
    public bool IsDelivery { get; init; }

    /// <summary>A credit sale (or the return of one): on the customer's account, no payments; uploaded as a Sales Invoice that
    /// stays unpaid in ERPNext, outside the drawer and the POS Closing Shift.</summary>
    public bool IsCredit { get; init; }

    /// <summary>The bill's customer; null = the POS Profile's default customer. A return keeps its original's (ERPNext requires
    /// the same customer on a return as on the bill it returns), e.g. a bill of another till made for a named customer.</summary>
    public string? Customer { get; init; }

    /// <summary>The customer's name, printed on the bill; null for the default customer (and on bills from before 1.5).</summary>
    public string? CustomerName { get; init; }
}

/// <summary>The POS Profile payment modes the till uses for cash and card.</summary>
public sealed record TenderModes(string Cash, string Card);

public static class ClientIds
{
    public static string Receipt(int till, DateTimeOffset at, long sequence) =>
        $"TILL{till.ToString(CultureInfo.InvariantCulture)}-{Stamp(at)}-{sequence.ToString("000000", CultureInfo.InvariantCulture)}";

    public static string Shift(int till, DateTimeOffset at) =>
        $"TILL{till.ToString(CultureInfo.InvariantCulture)}-SHIFT-{Stamp(at)}";

    /// <summary>True for a TillPOS client id ("TILL{n}-…"). Any other number a return refers to is the ERPNext name of a bill
    /// from another till (downloaded from ERPNext).</summary>
    public static bool IsTillId(string id) =>
        id.StartsWith("TILL", StringComparison.OrdinalIgnoreCase) && id.IndexOf('-', StringComparison.Ordinal) is > 4 and var dash
        && !id.AsSpan(4, dash - 4).ContainsAnyExceptInRange('0', '9');

    private static string Stamp(DateTimeOffset at) => at.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
}

public interface IReceiptStore
{
    long NextSequence();
    void Save(Receipt receipt);
    Receipt? Get(string clientId);
    IReadOnlyList<Receipt> ReturnsAgainst(string clientId);
    IReadOnlyList<Receipt> ByShift(string shiftClientId);
}
