using System.Globalization;
using TillPOS.Core.Catalog;
using TillPOS.Core.Sales;
using TillPOS.Core.Security;
using TillPOS.Core.Shifts;

namespace TillPOS.Sync.Upload;

/// <summary>What the till charged, kept beside the invoice payload (ERPNext calculates its own totals; these are compared with
/// them after the insert). RoundedTotal is the grand total when the bill does not use ERPNext's rounded total.</summary>
public sealed record ExpectedTotals(decimal GrandTotal, decimal RoundedTotal, bool UsesRoundedTotal)
{
    /// <summary>A credit sale: it stays unpaid in ERPNext, so only the total is compared (nothing paid, all outstanding).</summary>
    public bool OnCredit { get; init; }
}

/// <summary>A POS Invoice ready to insert, and the totals the till charged.</summary>
public sealed record InvoicePayload(Dictionary<string, object?> Doc, ExpectedTotals Expected);

/// <summary>The POS Invoice of a till receipt (sale or return), in the fields POS Awesome writes. The money is as charged:
/// ignore_pricing_rule = 1 and the till's rates; grand and rounded totals are not sent (ERPNext computes them and the
/// uploader compares them with <see cref="InvoicePayload.Expected"/>). Cash rows hold the cash tendered and change_amount the
/// change, as POS Awesome does. Returns carry negative quantities and payments, and return_against when the original
/// sale is known (a return without a receipt has none).</summary>
public static class PosInvoicePayload
{
    public const string Doctype = "POS Invoice";

    /// <param name="r">The receipt.</param>
    /// <param name="posProfile">The POS Profile of the shift's counter (ShiftOpening.Counter); the receipt's own PosProfile wins
    /// when it has one (saved at sale time).</param>
    /// <param name="profile">That profile's synced settings; the receipt's own Warehouse wins when it has one.</param>
    /// <param name="openingShiftErpName">The ERPNext name of the uploaded POS Opening Shift.</param>
    /// <param name="cashierUser">The cashier's ERPNext user (posa_cashier), if known.</param>
    /// <param name="till">The till's name (custom_till), e.g. "TILL2".</param>
    /// <param name="returnAgainstErpName">The ERPNext name of the original sale, for a return with a receipt.</param>
    /// <param name="originalRows">A return's lines matched to the original invoice's item rows (line number → the row's name in
    /// ERPNext), sent as pos_invoice_item: ERPNext refuses a return line it cannot link to its original row.</param>
    public static InvoicePayload Build(Receipt r, string posProfile, PosSettings profile, string openingShiftErpName, string? cashierUser,
        string till, string? returnAgainstErpName, IReadOnlyDictionary<int, string>? originalRows = null)
    {
        var posProfileName = string.IsNullOrWhiteSpace(r.PosProfile) ? posProfile : r.PosProfile;
        var warehouse = string.IsNullOrWhiteSpace(r.Warehouse) ? profile.Warehouse : r.Warehouse;
        var doc = new Dictionary<string, object?>
        {
            ["doctype"] = Doctype,
            ["is_pos"] = 1,
            ["pos_profile"] = posProfileName,
            ["company"] = profile.Company,
            ["customer"] = r.Customer ?? profile.Customer,
            ["set_posting_time"] = 1,
            ["posting_date"] = ErpFormat.Date(r.CreatedAt),
            ["posting_time"] = ErpFormat.Time(r.CreatedAt),
            ["selling_price_list"] = profile.PriceList,
            ["set_warehouse"] = warehouse,
            ["ignore_pricing_rule"] = 1,
        };
        if (!string.IsNullOrWhiteSpace(profile.TaxesAndCharges)) doc["taxes_and_charges"] = profile.TaxesAndCharges;
        // A bill taken with rounding disabled stays disabled; otherwise cash and split bills use the rounded total, and so does an
        // exact card bill (Receipt.ExactCardOnRoundedTotal), so every bill of the shift is rounded and the consolidation balances.
        var exactCard = r.ExactCardOnRoundedTotal && r.Kind == ReceiptKind.Sale && r.DisableRoundedTotal != true;
        var usesRounded = r.DisableRoundedTotal != true && (r.UsesErpRoundedTotal || exactCard);
        doc["disable_rounded_total"] = usesRounded ? 0 : 1;
        doc["items"] = r.Lines.Select(l => Item(l, warehouse, originalRows?.GetValueOrDefault(l.LineNo))).ToList();
        doc["payments"] = r.Payments
            .Select(p => new Dictionary<string, object?> { ["mode_of_payment"] = p.ModeOfPayment, ["amount"] = p.Amount })
            .ToList();
        if (r.Kind == ReceiptKind.Return)
        {
            // ERPNext's POS Invoice validation (validate_change_amount) computes paid_amount − grand_total for a return before it
            // fills paid_amount itself, and crashes (HTTP 500 TypeError) without it: a return sends what it pays back (negative).
            var paid = r.Payments.Sum(p => p.Amount);
            doc["paid_amount"] = paid;
            doc["base_paid_amount"] = paid;
            doc["change_amount"] = 0m;
        }
        else if (exactCard)
        {
            // The card machine charged the exact total; ERPNext gets the bill rounded like every other bill of the shift, paid by
            // card at its rounded total, with no change. The few fils between the two are the card's rounding (the till's Z report
            // keeps the exact card amount).
            // Not a "Rounding" payment row: consolidation (POS Invoice Merge Log) then fails "Debit and Credit not equal" by the
            // shift's sum of those rows once it passes ERPNext's 0.5 allowance (reproduced on dev with a live shift, 14 Dec 2026).
            // Not change either: change on a card bill is booked out of the cash account although no cash was given. Not a
            // write-off: ERPNext refuses it ("Partial Payment in POS Invoice is not allowed"). Not rounding disabled on the card
            // bill: a shift mixing rounded and unrounded bills fails by the unrounded bills' total.
            var payments = (List<Dictionary<string, object?>>)doc["payments"]!;
            var difference = r.RoundedTotal - r.Payments.Sum(p => p.Amount);
            if (payments.Count > 0) payments[^1]["amount"] = (decimal)payments[^1]["amount"]! + difference;
            doc["change_amount"] = 0m;
        }
        else
        {
            doc["change_amount"] = r.Change;
        }
        doc["posa_pos_opening_shift"] = openingShiftErpName;
        if (!string.IsNullOrWhiteSpace(cashierUser)) doc["posa_cashier"] = cashierUser;
        doc["posa_client_request_id"] = r.ClientId;
        doc["custom_till"] = till;
        if (r.Kind == ReceiptKind.Return)
        {
            doc["is_return"] = 1;
            if (!string.IsNullOrWhiteSpace(returnAgainstErpName)) doc["return_against"] = returnAgainstErpName;
        }
        doc["docstatus"] = 0; // inserted as a draft, checked, then submitted (Uploader)

        var expected = new ExpectedTotals(r.GrandTotal, usesRounded ? r.RoundedTotal : r.GrandTotal, usesRounded);
        return new InvoicePayload(doc, expected);
    }

    internal static Dictionary<string, object?> Item(ReceiptLine l, string warehouse, string? originalRow)
    {
        var item = new Dictionary<string, object?>
        {
            ["item_code"] = l.ItemCode,
            ["item_name"] = l.ItemName,
            ["qty"] = l.Qty,
            ["uom"] = l.Uom,
            ["conversion_factor"] = l.ConversionFactor,
            ["price_list_rate"] = l.PriceListRate,
            ["rate"] = l.Rate,
        };
        if (!string.IsNullOrWhiteSpace(l.Barcode)) item["barcode"] = l.Barcode;
        item["warehouse"] = warehouse;
        if (!string.IsNullOrWhiteSpace(l.ItemTaxTemplate)) item["item_tax_template"] = l.ItemTaxTemplate;
        // POS Awesome's row id is a text field; the till's line number is unique within the bill.
        item["posa_row_id"] = l.LineNo.ToString(CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(originalRow)) item["pos_invoice_item"] = originalRow;
        return item;
    }
}

/// <summary>The POS Awesome POS Opening Shift of a till shift, with the opening float per payment mode.</summary>
public static class OpeningShiftPayload
{
    public const string Doctype = "POS Opening Shift";

    public static Dictionary<string, object?> Build(ShiftOpening opening, string posProfile, string company, string erpUser) => new()
    {
        ["doctype"] = Doctype,
        ["period_start_date"] = ErpFormat.DateTime(opening.OpenedAt),
        ["posting_date"] = ErpFormat.Date(opening.OpenedAt),
        ["company"] = company,
        ["pos_profile"] = posProfile,
        ["user"] = erpUser,
        ["balance_details"] = opening.OpeningAmounts
            .Select(p => new Dictionary<string, object?> { ["mode_of_payment"] = p.ModeOfPayment, ["amount"] = p.Amount })
            .ToList(),
        ["custom_offline_id"] = opening.ClientId,
        ["custom_opened_by"] = opening.CashierName ?? opening.Cashier,
        ["custom_opened_by_user"] = opening.CashierUser,
        ["docstatus"] = 0,
    };
}

/// <summary>The cashiers of a shift, one line each ("Sajjad Ali: 270 bills, 4236.86"), biggest first; for the closing's
/// custom_cashier_sales (the user field stays the till's ERPNext user).</summary>
public static class CashierSalesText
{
    public static string For(IEnumerable<Receipt> receipts) => string.Join("\n", receipts
        .GroupBy(r => string.IsNullOrWhiteSpace(r.CashierName) ? r.Cashier : r.CashierName!)
        .Select(g => (Name: g.Key, Bills: g.Count(), Amount: g.Sum(r => r.GrandTotal + r.RoundingDifference)))
        .OrderByDescending(c => c.Amount).ThenBy(c => c.Name, StringComparer.Ordinal)
        .Select(c => $"{c.Name}: {c.Bills.ToString(CultureInfo.InvariantCulture)} bills, " +
            decimal.Round(c.Amount, 2, MidpointRounding.AwayFromZero).ToString("0.00", CultureInfo.InvariantCulture)));
}

/// <summary>The POS Awesome POS Closing Shift of a closed till shift: every uploaded invoice of the shift, the totals, no
/// pos_payments (POS Awesome fills them from Payment Entries), the VAT per tax account (taxes) and the blind-count reconciliation per payment mode (opening,
/// expected, counted, difference) from <see cref="ShiftClosing"/>. Submittable documents are built as drafts (docstatus 0):
/// the uploader submits them after its checks.</summary>
/// <summary>A submitted POS Invoice in ERPNext linked to a shift's opening (posa_pos_opening_shift), for its closing's list.</summary>
public sealed record LinkedInvoice(string PosInvoice, string PostingDate, string? Customer, decimal GrandTotal);

public static class ClosingShiftPayload
{
    public const string Doctype = "POS Closing Shift";

    /// <param name="opening">The shift as opened.</param>
    /// <param name="closing">The shift's local closing (blind count).</param>
    /// <param name="openingErpName">The ERPNext name of the uploaded POS Opening Shift.</param>
    /// <param name="invoices">The shift's receipts with their ERPNext names, oldest first.</param>
    /// <param name="posProfile">The shift's POS Profile.</param>
    /// <param name="company">The profile's company.</param>
    /// <param name="erpUser">The till's ERPNext user.</param>
    /// <param name="customer">The POS Profile's customer (each transaction names it, unless the bill has its own).</param>
    /// <param name="taxTemplate">The profile's Sales Taxes and Charges Template: its account heads and rates for the taxes rows.</param>
    /// <param name="currency">The profile's currency (e.g. AED), for each reconciliation row.</param>
    /// <param name="shiftReceipts">Every bill of the shift, uploaded or not (total_quantity); default: <paramref name="invoices"/>.
    /// The totals, the VAT and the reconciliation come from <paramref name="closing"/> (the till's figures for every paid bill),
    /// so a bill ERPNext refused is still counted there; only pos_transactions lists what is in ERPNext.</param>
    /// <param name="linked">Submitted invoices already in ERPNext under this opening that are not among <paramref name="invoices"/>
    /// (bills of an earlier shift sent late with this one), listed so ERPNext consolidates them with this shift.</param>
    public static Dictionary<string, object?> Build(ShiftOpening opening, ShiftClosing closing, string openingErpName,
        IReadOnlyList<(string ErpName, Receipt Receipt)> invoices, string posProfile, string company, string erpUser, string customer,
        SalesTaxTemplate? taxTemplate = null, string? currency = null, IReadOnlyList<Receipt>? shiftReceipts = null,
        IReadOnlyList<LinkedInvoice>? linked = null) => new()
    {
        ["doctype"] = Doctype,
        ["pos_opening_shift"] = openingErpName,
        ["period_start_date"] = ErpFormat.DateTime(opening.OpenedAt),
        ["period_end_date"] = ErpFormat.DateTime(closing.ClosedAt),
        ["posting_date"] = ErpFormat.Date(closing.ClosedAt),
        ["company"] = company,
        ["pos_profile"] = posProfile,
        ["user"] = erpUser,
        ["grand_total"] = closing.GrandTotal,
        ["net_total"] = closing.NetTotal,
        ["total_quantity"] = (shiftReceipts ?? invoices.Select(i => i.Receipt).ToList()).Sum(r => r.Lines.Sum(l => l.Qty)),
        ["pos_transactions"] = invoices
            .Select(i => new Dictionary<string, object?>
            {
                ["pos_invoice"] = i.ErpName,
                ["posting_date"] = ErpFormat.Date(i.Receipt.CreatedAt),
                ["customer"] = i.Receipt.Customer ?? customer,
                ["grand_total"] = i.Receipt.GrandTotal,
            })
            .Concat((linked ?? []).Where(l => invoices.All(i => i.ErpName != l.PosInvoice)).Select(l => new Dictionary<string, object?>
            {
                ["pos_invoice"] = l.PosInvoice,
                ["posting_date"] = l.PostingDate,
                ["customer"] = l.Customer ?? customer,
                ["grand_total"] = l.GrandTotal,
            }))
            .ToList(),
        // POS Awesome fills pos_payments from Payment Entries (credit sales paid later); the till's bills are paid at the counter,
        // so it sends none. To be confirmed by the sandbox Live run.
        ["pos_payments"] = new List<Dictionary<string, object?>>(),
        ["taxes"] = Taxes(taxTemplate, closing.TotalTaxes),
        ["payment_reconciliation"] = closing.Modes
            .Select(m => new Dictionary<string, object?>
            {
                ["mode_of_payment"] = m.ModeOfPayment,
                // POS Awesome's "POS Closing Shift Detail" takes the count in closing_amount_in_currency and derives
                // closing_amount from it (sending only the base fields stores 0); the base fields are kept as well.
                ["currency"] = currency,
                ["opening_amount_in_currency"] = m.Opening,
                ["expected_amount_in_currency"] = m.Expected,
                ["closing_amount_in_currency"] = m.Counted,
                ["difference_in_currency"] = m.Difference,
                ["opening_amount"] = m.Opening,
                ["expected_amount"] = m.Expected,
                ["closing_amount"] = m.Counted,
                ["difference"] = m.Difference,
            })
            .ToList(),
        ["custom_offline_id"] = closing.ShiftClientId,
        ["custom_opened_by"] = opening.CashierName ?? opening.Cashier,
        ["custom_closed_by"] = closing.ClosedByName ?? closing.ClosedBy,
        ["custom_closed_by_user"] = closing.ClosedByUser,
        ["custom_cashier_sales"] = CashierSalesText.For(shiftReceipts ?? invoices.Select(i => i.Receipt).ToList()),
        ["docstatus"] = 0,
    };

    /// <summary>The shift's VAT per tax account: the bills' total taxes on the template's one row, or shared by rate over several
    /// rows (rounded to 3 decimals, the last row takes the remainder). No template, no rows.</summary>
    private static List<Dictionary<string, object?>> Taxes(SalesTaxTemplate? template, decimal total)
    {
        var rows = template?.Rows.OrderBy(r => r.Idx).ToList() ?? [];
        var rates = rows.Sum(r => r.Rate);
        var result = new List<Dictionary<string, object?>>();
        var left = total;
        for (var i = 0; i < rows.Count; i++)
        {
            var amount = i == rows.Count - 1 ? left : rates == 0m ? 0m : Math.Round(total * rows[i].Rate / rates, 3, MidpointRounding.ToEven);
            left -= amount;
            result.Add(new Dictionary<string, object?> { ["account_head"] = rows[i].AccountHead, ["rate"] = rows[i].Rate, ["amount"] = amount });
        }
        return result;
    }
}

/// <summary>A supervisor approval as a row of the custom DocType "TillPOS Approval" (admin setup, plan 2b Tasks 7 and 8; not
/// submittable, so no docstatus). Cashier and supervisor are POS Cashier ids; shift and invoice are ERPNext names when known.</summary>
public static class ApprovalPayload
{
    public const string Doctype = "TillPOS Approval";

    public static Dictionary<string, object?> Build(ApprovalRecord a, string till, string? shiftErpName, string? invoiceErpName) => new()
    {
        ["doctype"] = Doctype,
        ["action"] = a.Action.ToString(),
        ["cashier"] = Blank(a.CashierId),
        ["supervisor"] = Blank(a.SupervisorId),
        ["shift"] = Blank(shiftErpName),
        ["invoice"] = Blank(invoiceErpName),
        ["item_code"] = Blank(a.ItemCode),
        ["amount"] = a.Amount,
        ["reason"] = Blank(a.Reason),
        ["at"] = ErpFormat.DateTime(a.At),
        ["till"] = till,
        ["custom_offline_id"] = a.Id,
    };

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}

/// <summary>A credit sale (or its return) as a Sales Invoice on the customer's account, made the way the shop's own hotel invoices
/// are: not a POS bill, stock taken from the warehouse, VAT from the profile's template, unrounded, due in 30 days, unpaid. The
/// till's bill id (posa_client_request_id, unique) makes it upload exactly once. A return reduces the original's outstanding.</summary>
public static class CreditInvoicePayload
{
    public const string Doctype = "Sales Invoice";
    public const int DueDays = 30;

    public static InvoicePayload Build(Receipt r, PosSettings profile, string? cashierUser, string till, string? returnAgainstErpName)
    {
        if (string.IsNullOrWhiteSpace(r.Customer)) throw new InvalidOperationException($"Credit bill {r.ClientId} has no customer.");
        var warehouse = string.IsNullOrWhiteSpace(r.Warehouse) ? profile.Warehouse : r.Warehouse;
        var doc = new Dictionary<string, object?>
        {
            ["doctype"] = Doctype,
            ["is_pos"] = 0,
            ["update_stock"] = 1,
            ["company"] = profile.Company,
            ["customer"] = r.Customer,
            ["set_posting_time"] = 1,
            ["posting_date"] = ErpFormat.Date(r.CreatedAt),
            ["posting_time"] = ErpFormat.Time(r.CreatedAt),
            ["due_date"] = ErpFormat.Date(r.CreatedAt.AddDays(DueDays)),
            ["selling_price_list"] = profile.PriceList,
            ["set_warehouse"] = warehouse,
            ["ignore_pricing_rule"] = 1,
            ["disable_rounded_total"] = 1,
            ["items"] = r.Lines.Select(l => PosInvoicePayload.Item(l, warehouse, null)).ToList(),
            ["posa_client_request_id"] = r.ClientId,
            ["remarks"] = $"Credit sale from TillPOS {till}, bill {r.ClientId}",
        };
        if (!string.IsNullOrWhiteSpace(profile.TaxesAndCharges)) doc["taxes_and_charges"] = profile.TaxesAndCharges;
        if (!string.IsNullOrWhiteSpace(cashierUser)) doc["posa_cashier"] = cashierUser;
        if (r.Kind == ReceiptKind.Return)
        {
            doc["is_return"] = 1;
            if (!string.IsNullOrWhiteSpace(returnAgainstErpName))
            {
                doc["return_against"] = returnAgainstErpName;
                doc["update_outstanding_for_self"] = 0;   // the credit note reduces what the original invoice still owes
            }
        }
        doc["docstatus"] = 0; // inserted as a draft, checked, then submitted (Uploader)
        return new InvoicePayload(doc, new ExpectedTotals(r.GrandTotal, r.GrandTotal, false) { OnCredit = true });
    }
}
