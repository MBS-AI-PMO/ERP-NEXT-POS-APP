using System.Globalization;
using TillPOS.Core.Reports;
using static TillPOS.Printing.ReceiptRenderer;

namespace TillPOS.Printing;

/// <summary>The Reports window's summary on the receipt printer (or a text file when no printer is set): shop header, title,
/// the filters, the summary figures, the money (cash kept, card, credit), the deliveries made by the end of the period and still
/// unpaid then (count and worth; they ignore the payment filter), who printed it and when. Never opens the drawer.</summary>
public static class ReportSummaryRenderer
{
    private const int LabelWidth = 9;   // "Cashier  "

    public static IReadOnlyList<PrintLine> Layout(string title, ReportFilter filter, ReportSummary summary, int deliveriesUnpaid,
        decimal deliveriesUnpaidWorth, string printedBy, ReceiptHeader h, DateTimeOffset printedAt, PaperWidth paper)
    {
        var w = (int)paper;
        var lines = new List<PrintLine>();
        void Add(string text, LineStyle style = LineStyle.Normal) => lines.Add(new PrintLine(text, style));
        void Rule() => Add(new string('-', w));
        void Heading(string text) { Rule(); foreach (var part in Wrap(text, w)) Add(part, LineStyle.Bold); }
        void Row(string label, string value, LineStyle style = LineStyle.Normal)
        {
            if (label.Length + 1 + value.Length <= w) { Add(Pair(label, value, w), style); return; }
            foreach (var part in Wrap(label, w)) Add(part, style);
            Add(value.PadLeft(w), style);
        }
        void Fld(string label, string value) { foreach (var text in Field(label, value, w, LabelWidth)) Add(text); }
        string Day(DateOnly d) => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        string N(int n) => n.ToString(CultureInfo.InvariantCulture);

        foreach (var part in Wrap(h.CompanyName, w)) Add(Center(part, w), LineStyle.Bold);
        if (!string.IsNullOrWhiteSpace(h.Address)) foreach (var part in Wrap(h.Address, w)) Add(Center(part, w));
        if (!string.IsNullOrWhiteSpace(h.Phone)) foreach (var part in Wrap("TEL : " + h.Phone, w)) Add(Center(part, w));
        if (!string.IsNullOrWhiteSpace(h.Trn)) foreach (var part in Wrap("TRN : " + h.Trn, w)) Add(Center(part, w));
        foreach (var part in Wrap(title.ToUpperInvariant(), w / 2)) Add(part, LineStyle.Title);
        foreach (var part in Wrap(h.TillName, w)) Add(Center(part, w));

        Heading("FILTERS");
        Fld("From", Day(filter.From));
        Fld("To", Day(filter.To));
        Fld("Cashier", string.IsNullOrWhiteSpace(filter.Cashier) ? "All" : filter.Cashier);
        Fld("Counter", string.IsNullOrWhiteSpace(filter.Counter) ? "All" : filter.Counter);
        Fld("Payment", filter.Payment.ToString());

        Heading("SUMMARY");
        Row($"Bills (sales)", N(summary.Bills));
        Row("Returns", N(summary.Returns));
        Row("Gross sales", Money(summary.Gross));
        Row("Offers", Money(-summary.Offers));
        Row("Sales", Money(summary.Sales));
        Row("Returns amount", Money(summary.ReturnsAmount));
        Row("Rounding", Money(summary.Rounding));
        Add(new string(' ', w - 12) + new string('-', 12));
        Row("NET SALES", Money(summary.NetSales), LineStyle.Bold);
        Row("VAT included", Money(summary.Vat));
        Row("Net excl. VAT", Money(summary.NetExclVat));

        Heading("MONEY");
        var m = summary.Money;
        Row("Cash kept", Money(m.CashKept));
        Row("Card", Money(m.Card));
        Row("Credit (on account)", Money(m.Credit));
        if (m.SplitCash != 0m || m.SplitCard != 0m)
        {
            Row("Split bills: cash", Money(m.SplitCash));
            Row("Split bills: card", Money(m.SplitCard));
        }
        Row($"Deliveries unpaid ({N(deliveriesUnpaid)})", Money(deliveriesUnpaidWorth));
        Rule();

        foreach (var part in Wrap("Printed by " + printedBy, w)) Add(part);
        foreach (var text in Field("Printed", printedAt.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture), w, LabelWidth)) Add(text);
        return lines;
    }

    public static IReadOnlyList<string> TextLines(string title, ReportFilter filter, ReportSummary summary, int deliveriesUnpaid,
        decimal deliveriesUnpaidWorth, string printedBy, ReceiptHeader h, DateTimeOffset printedAt, PaperWidth paper) =>
        PlainText(Layout(title, filter, summary, deliveriesUnpaid, deliveriesUnpaidWorth, printedBy, h, printedAt, paper), paper);

    public static byte[] EscPosBytes(string title, ReportFilter filter, ReportSummary summary, int deliveriesUnpaid,
        decimal deliveriesUnpaidWorth, string printedBy, ReceiptHeader h, DateTimeOffset printedAt, PaperWidth paper) =>
        StyledBytes(Layout(title, filter, summary, deliveriesUnpaid, deliveriesUnpaidWorth, printedBy, h, printedAt, paper), openDrawer: false);
}
