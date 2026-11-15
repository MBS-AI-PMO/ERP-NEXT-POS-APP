using System.Globalization;
using TillPOS.Core.Sales;
using TillPOS.Core.Shifts;
using static TillPOS.Printing.ReceiptRenderer;

namespace TillPOS.Printing;

/// <summary>The shift report printed when a shift closes (bills, totals, VAT and expected / counted / difference per payment
/// mode) and the till's Day End (Z) report over all the shifts since the last one. Printed through the same styled-line
/// pipeline as receipts, never with a drawer kick.</summary>
public static class ShiftReportRenderer
{
    private const int LabelWidth = 8;    // "Cashier "
    private const string Signature = "Signature: ____________________";

    /// <param name="firstCountDifference">The first count's cash difference when a recount changed it; printed when given.</param>
    /// <param name="details">The end-of-shift sections; null prints the short report.</param>
    public static IReadOnlyList<PrintLine> Layout(ShiftOpening opening, ShiftClosing closing, ReceiptHeader h, string cashierName,
        string? approvedBy, PaperWidth paper, decimal? firstCountDifference = null, DeliverySummary? deliveries = null,
        ShiftReportDetails? details = null)
    {
        if (details is not null) return Detailed(opening, closing, h, approvedBy, paper, firstCountDifference, deliveries, details);
        var w = (int)paper;
        var lines = new List<PrintLine>();
        void Add(string text, LineStyle style = LineStyle.Normal) => lines.Add(new PrintLine(text, style));
        void Rule() => Add(new string('-', w));

        foreach (var part in Wrap(h.CompanyName, w)) Add(Center(part, w), LineStyle.Bold);
        foreach (var part in Wrap("SHIFT REPORT", w / 2)) Add(part, LineStyle.Title);
        foreach (var text in Field("Shift", opening.ClientId, w, LabelWidth)) Add(text);
        foreach (var text in Field("Till", h.TillName, w, LabelWidth)) Add(text);
        // The counter's label when the shift was opened; a shift from before counters has none and prints no line.
        var counter = !string.IsNullOrWhiteSpace(opening.CounterName) ? opening.CounterName : opening.Counter;
        if (!string.IsNullOrWhiteSpace(counter)) foreach (var text in Field("Counter", counter, w, LabelWidth)) Add(text);
        foreach (var text in Field("Cashier", cashierName, w, LabelWidth)) Add(text);
        foreach (var text in Field("Opened", Time(opening.OpenedAt), w, LabelWidth)) Add(text);
        foreach (var text in Field("Closed", Time(closing.ClosedAt), w, LabelWidth)) Add(text);
        Rule();

        Add(Pair("Bills (sales)", closing.Sales.ToString(CultureInfo.InvariantCulture), w));
        if (closing.Returns > 0) Add(Pair("Returns", closing.Returns.ToString(CultureInfo.InvariantCulture), w));
        Add(Pair("Total incl. VAT", Money(closing.GrandTotal), w));
        Add(Pair("VAT", Money(closing.TotalTaxes), w));
        Rule();

        var table = ModeTable.For(paper);
        foreach (var text in table.Header()) Add(text, LineStyle.Bold);
        foreach (var mode in closing.Modes)
            foreach (var text in table.Rows(mode)) Add(text);
        Rule();
        Footer(lines, w, approvedBy, firstCountDifference, deliveries);
        return lines;
    }

    /// <summary>Deliveries, the recount, the supervisor and the signature line (both report forms end with these).</summary>
    private static void Footer(List<PrintLine> lines, int w, string? approvedBy, decimal? firstCountDifference, DeliverySummary? deliveries)
    {
        void Add(string text, LineStyle style = LineStyle.Normal) => lines.Add(new PrintLine(text, style));
        void Rule() => Add(new string('-', w));

        if (deliveries is { PaidCount: > 0 } paid)
            Add(Pair($"Deliveries paid ({paid.PaidCount.ToString(CultureInfo.InvariantCulture)})", Money(paid.PaidTotal), w));
        if (deliveries is { StillOut.Count: > 0 } outstanding)
        {
            foreach (var part in Wrap("DELIVERIES STILL OUT (not in the drawer): " +
                outstanding.StillOut.Count.ToString(CultureInfo.InvariantCulture), w)) Add(part, LineStyle.Bold);
            foreach (var d in outstanding.StillOut)
            {
                var amount = Money(d.CardToCollect);
                if (d.ClientId.Length + 1 + amount.Length <= w) Add(Pair(d.ClientId, amount, w));
                else { Add(Fit(d.ClientId, w)); Add(amount.PadLeft(w)); }
            }
            Add(Pair("Total to collect", Money(outstanding.StillOut.Sum(d => d.CardToCollect)), w));
            Rule();
        }

        if (firstCountDifference is { } first)
            foreach (var part in Wrap("First count difference: " + Money(first), w)) Add(part);
        if (!string.IsNullOrWhiteSpace(approvedBy))
            foreach (var part in Wrap("Closed with supervisor: " + approvedBy, w)) Add(part);
        Add(Fit(Signature, w));
    }

    /// <summary>The end-of-shift report: shift details, sales details, payment details, department-wise sales, cashier-wise sales
    /// and payments, the blind-count table (cash drawer), holds and voids, then the usual footer.</summary>
    private static List<PrintLine> Detailed(ShiftOpening opening, ShiftClosing closing, ReceiptHeader h, string? approvedBy,
        PaperWidth paper, decimal? firstCountDifference, DeliverySummary? deliveries, ShiftReportDetails d)
    {
        var w = (int)paper;
        var s = new Sheet(w);
        var lines = s.Lines;
        void Add(string text, LineStyle style = LineStyle.Normal) => s.Add(text, style);
        void Rule() => s.Rule();
        void Heading(string text) => s.Heading(text);
        const int Lw = 12;   // "Shift start "

        s.ShopHeader(h);
        Add("END OF SHIFT", LineStyle.Title);
        var counter = !string.IsNullOrWhiteSpace(opening.CounterName) ? opening.CounterName : opening.Counter;
        foreach (var part in Wrap(string.IsNullOrWhiteSpace(counter) ? h.TillName : $"{h.TillName} - {counter}", w)) Add(Center(part, w));

        Heading("SHIFT DETAILS");
        foreach (var text in Field("Shift", opening.ClientId, w, Lw)) Add(text);
        foreach (var text in Field("Opened by", opening.CashierName ?? opening.Cashier, w, Lw)) Add(text);
        foreach (var text in Field("Closed by", closing.ClosedByName ?? closing.ClosedBy ?? "", w, Lw)) Add(text);
        foreach (var text in Field("Shift start", Time(opening.OpenedAt), w, Lw)) Add(text);
        foreach (var text in Field("Shift end", Time(closing.ClosedAt), w, Lw)) Add(text);
        if (d.FirstBill is not null) foreach (var text in Field("First bill", d.FirstBill, w, Lw)) Add(text);
        if (d.LastBill is not null) foreach (var text in Field("Last bill", d.LastBill, w, Lw)) Add(text);

        s.SalesToCashiers(d);

        Heading("CASH DRAWER");
        var table = ModeTable.For(paper);
        foreach (var text in table.Header()) Add(text, LineStyle.Bold);
        foreach (var mode in closing.Modes)
            foreach (var text in table.Rows(mode)) Add(text);

        s.HoldsAndVoids(d.Activity);
        Rule();

        Footer(lines, w, approvedBy, firstCountDifference, deliveries);
        return lines;
    }

    /// <summary>The Day End (Z) report: the period, each shift with its cashier and blind count, then the sales, payment,
    /// department and cashier sections and the holds and voids added up over all the shifts.</summary>
    /// <param name="copy">A reprint: a centred bold "*** COPY ***" line follows the title block.</param>
    public static IReadOnlyList<PrintLine> DayEndLayout(DayEndReportData data, ReceiptHeader h, string runBy, DateTimeOffset ranAt, PaperWidth paper, bool copy = false)
    {
        var w = (int)paper;
        var s = new Sheet(w);
        const int Lw = 12;
        string N(int n) => n.ToString(CultureInfo.InvariantCulture);

        s.ShopHeader(h);
        s.Add("DAY END (Z)", LineStyle.Title);
        foreach (var part in Wrap(h.TillName, w)) s.Add(Center(part, w));
        if (copy) s.Add(Center("*** COPY ***", w), LineStyle.Bold);

        s.Heading("DAY DETAILS");
        foreach (var text in Field("From", Time(data.From), w, Lw)) s.Add(text);
        foreach (var text in Field("To", Time(data.To), w, Lw)) s.Add(text);
        foreach (var text in Field("Shifts", N(data.Shifts.Count), w, Lw)) s.Add(text);
        foreach (var text in Field("Cashiers", N(data.Totals.Cashiers.Count), w, Lw)) s.Add(text);
        if (data.Totals.FirstBill is { } first) foreach (var text in Field("First bill", first, w, Lw)) s.Add(text);
        if (data.Totals.LastBill is { } last) foreach (var text in Field("Last bill", last, w, Lw)) s.Add(text);

        s.Heading("SHIFTS");
        var table = ModeTable.For(paper);
        foreach (var shift in data.Shifts)
        {
            foreach (var part in Wrap(shift.Cashier.ToUpperInvariant(), w)) s.Add(part, LineStyle.Bold);
            if (!string.IsNullOrWhiteSpace(shift.Counter)) foreach (var text in Field("Counter", shift.Counter, w, Lw)) s.Add(text);
            foreach (var text in Field("Shift start", Time(shift.OpenedAt), w, Lw)) s.Add(text);
            foreach (var text in Field("Shift end", Time(shift.ClosedAt), w, Lw)) s.Add(text);
            if (!string.IsNullOrWhiteSpace(shift.ClosedBy) && shift.ClosedBy != shift.Cashier)
                foreach (var text in Field("Closed by", shift.ClosedBy, w, Lw)) s.Add(text);
            foreach (var text in table.Header()) s.Add(text, LineStyle.Bold);
            foreach (var mode in shift.Modes)
                foreach (var text in table.Rows(mode)) s.Add(text);
            s.Add("");
        }
        s.Add("Total difference", LineStyle.Bold);
        foreach (var difference in data.TotalDifferences) s.Row("  " + difference.Name, Money(difference.Amount));

        s.SalesToCashiers(data.Totals);
        s.HoldsAndVoids(data.Totals.Activity);
        s.Rule();

        if (data.DeliveriesPaid > 0) s.Row($"Deliveries paid ({N(data.DeliveriesPaid)})", Money(data.DeliveriesPaidTotal));
        if (data.DeliveriesOut > 0) s.Row($"Deliveries still out ({N(data.DeliveriesOut)})", Money(data.DeliveriesOutTotal));
        foreach (var part in Wrap("Day End by supervisor: " + runBy, w)) s.Add(part);
        foreach (var text in Field("Printed", Time(ranAt), w, Lw)) s.Add(text);
        s.Add(Fit(Signature, w));
        return s.Lines;
    }

    /// <summary>Plain text of the Day End report (the report file when no printer is configured).</summary>
    public static IReadOnlyList<string> DayEndTextLines(DayEndReportData data, ReceiptHeader h, string runBy, DateTimeOffset ranAt, PaperWidth paper, bool copy = false) =>
        PlainText(DayEndLayout(data, h, runBy, ranAt, paper, copy), paper);

    /// <summary>ESC/POS bytes of the Day End report; the drawer is never opened.</summary>
    public static byte[] DayEndEscPosBytes(DayEndReportData data, ReceiptHeader h, string runBy, DateTimeOffset ranAt, PaperWidth paper, bool copy = false) =>
        StyledBytes(DayEndLayout(data, h, runBy, ranAt, paper, copy), openDrawer: false);

    /// <summary>The report lines being built, with the sections the shift and Day End reports share.</summary>
    private sealed class Sheet(int w)
    {
        public List<PrintLine> Lines { get; } = [];

        public void Add(string text, LineStyle style = LineStyle.Normal) => Lines.Add(new PrintLine(text, style));
        public void Rule() => Add(new string('-', w));
        public void Heading(string text) { Rule(); foreach (var part in Wrap(text, w)) Add(part, LineStyle.Bold); }

        public void Row(string label, string value, LineStyle style = LineStyle.Normal)
        {
            if (label.Length + 1 + value.Length <= w) { Add(Pair(label, value, w), style); return; }
            foreach (var part in Wrap(label, w)) Add(part, style);
            Add(value.PadLeft(w), style);
        }

        private void Total(decimal amount) { Add(new string(' ', w - 12) + new string('-', 12)); Row("Total", Money(amount), LineStyle.Bold); }
        private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

        public void ShopHeader(ReceiptHeader h)
        {
            foreach (var part in Wrap(h.CompanyName, w)) Add(Center(part, w), LineStyle.Bold);
            if (!string.IsNullOrWhiteSpace(h.Address)) foreach (var part in Wrap(h.Address, w)) Add(Center(part, w));
            if (!string.IsNullOrWhiteSpace(h.Phone)) foreach (var part in Wrap("TEL : " + h.Phone, w)) Add(Center(part, w));
            if (!string.IsNullOrWhiteSpace(h.Trn)) foreach (var part in Wrap("TRN : " + h.Trn, w)) Add(Center(part, w));
        }

        /// <summary>Sales details, payment details, department-wise sales, cashier-wise sales and payments by cashier.</summary>
        public void SalesToCashiers(ShiftReportDetails d)
        {
            Heading("SALES DETAILS");
            Row("Gross sales", Money(d.GrossSales));
            Row("Line discount", Money(-d.LineDiscount));
            Row("Invoice discount", Money(0m));
            Row($"Sales ({N(d.Sales)} bills)", Money(d.SalesAmount));
            Row($"Returns ({N(d.Returns)})", Money(d.ReturnsAmount));
            Row("Rounding", Money(d.Rounding));
            Add(new string(' ', w - 12) + new string('-', 12));
            Row("NET SALES", Money(d.NetSales), LineStyle.Bold);
            Row("VAT included", Money(d.Vat));
            Row("Net excl. VAT", Money(d.NetExclVat));
            Row("Average bill", Money(d.AverageBill));

            Heading("PAYMENT DETAILS");
            foreach (var p in d.Payments) Row(p.Name, Money(p.Amount));
            Total(d.Payments.Sum(p => p.Amount));

            // Credit sales are not in the drawer: they are unpaid Sales Invoices on these customers' accounts in ERPNext.
            if (d.CreditCustomers.Count > 0)
            {
                Heading("CREDIT SALES (ON ACCOUNT)");
                foreach (var c in d.CreditCustomers) Row($"{c.Name} ({N(c.Count)})", Money(c.Amount));
                Total(d.CreditCustomers.Sum(c => c.Amount));
            }

            Heading("DEPARTMENT-WISE SALES");
            foreach (var dep in d.Departments) Row(dep.Name, Money(dep.Amount));
            Total(d.Departments.Sum(x => x.Amount));

            Heading("CASHIER-WISE SALES");
            foreach (var c in d.Cashiers) Row($"{c.Cashier} ({N(c.Bills)})", Money(c.Amount));
            Total(d.Cashiers.Sum(c => c.Amount));

            Heading("PAYMENTS BY CASHIER");
            foreach (var c in d.Cashiers)
            {
                foreach (var part in Wrap(c.Cashier.ToUpperInvariant(), w)) Add(part, LineStyle.Bold);
                foreach (var p in c.Payments) Row("  " + p.Name, Money(p.Amount));
            }
        }

        public void HoldsAndVoids(ShiftActivity a)
        {
            Heading("HOLDS AND VOIDS");
            Row("Bills held", N(a.Holds));
            Row("Bills recalled", N(a.Recalls));
            Row("Held bills deleted", N(a.HeldBillsDeleted));
            Row("Item voids", N(a.ItemVoids));
            Row("Item void amount", Money(-a.ItemVoidAmount));
            Row("Bill voids", N(a.BillVoids));
            Row("Bill void amount", Money(-a.BillVoidAmount));
            Row("No-sale drawer opens", N(a.NoSaleDrawerOpens));
            Row("Returns without receipt", N(a.ReturnsWithoutReceipt));
            Row("Bills reprinted", N(a.Reprints));
        }
    }

    /// <summary>Plain text (the report file when no printer is configured).</summary>
    public static IReadOnlyList<string> TextLines(ShiftOpening opening, ShiftClosing closing, ReceiptHeader h, string cashierName,
        string? approvedBy, PaperWidth paper, decimal? firstCountDifference = null, DeliverySummary? deliveries = null,
        ShiftReportDetails? details = null) =>
        PlainText(Layout(opening, closing, h, cashierName, approvedBy, paper, firstCountDifference, deliveries, details), paper);

    /// <summary>ESC/POS bytes for the thermal printer; the drawer is never opened.</summary>
    public static byte[] EscPosBytes(ShiftOpening opening, ShiftClosing closing, ReceiptHeader h, string cashierName, string? approvedBy,
        PaperWidth paper, decimal? firstCountDifference = null, DeliverySummary? deliveries = null, ShiftReportDetails? details = null) =>
        StyledBytes(Layout(opening, closing, h, cashierName, approvedBy, paper, firstCountDifference, deliveries, details), openDrawer: false);

    private static string Time(DateTimeOffset at) => at.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Mode / Expected / Counted / Difference. At 80 mm a mode is one row (name, then the three amounts); at 58 mm the
    /// name has its own line and the amounts follow, indented. A name too long for its column also gets its own line(s).
    /// Every amount is right-aligned in its cell; if an amount is too wide for the row, the mode falls back to one
    /// "label  amount" line per value, so nothing is cut and nothing passes the paper edge.</summary>
    private sealed record ModeTable(int Width, int NameWidth, int ExpectedWidth, int CountedWidth, int DifferenceWidth)
    {
        // 80 mm: name 15 + 11 + 11 + 11 = 48. 58 mm: indent 2 + 9 + 10 + 11 = 32 (the name is on its own line).
        public static ModeTable For(PaperWidth paper) =>
            paper == PaperWidth.Mm58 ? new(32, 0, 9, 10, 11) : new((int)paper, 15, 11, 11, 11);

        private bool NameOnOwnLine => NameWidth == 0;
        private int Indent => NameOnOwnLine ? Width - ExpectedWidth - CountedWidth - DifferenceWidth : NameWidth;

        public IEnumerable<string> Header()
        {
            if (NameOnOwnLine) yield return "Mode";
            yield return (NameOnOwnLine ? "" : "Mode").PadRight(Indent) + Amounts("Expected", "Counted", "Difference");
        }

        public IEnumerable<string> Rows(ShiftModeSummary mode)
        {
            var amounts = Amounts(Money(mode.Expected), Money(mode.Counted), Money(mode.Difference));
            if (Indent + amounts.Length > Width)
            {
                foreach (var part in Wrap(mode.ModeOfPayment, Width)) yield return part;
                yield return Pair("  Expected", Money(mode.Expected), Width);
                yield return Pair("  Counted", Money(mode.Counted), Width);
                yield return Pair("  Difference", Money(mode.Difference), Width);
                yield break;
            }
            if (!NameOnOwnLine && mode.ModeOfPayment.Length < NameWidth)
            {
                yield return mode.ModeOfPayment.PadRight(Indent) + amounts;
                yield break;
            }
            foreach (var part in Wrap(mode.ModeOfPayment, Width)) yield return part;
            yield return new string(' ', Indent) + amounts;
        }

        private string Amounts(string expected, string counted, string difference) =>
            Cell(expected, ExpectedWidth) + Cell(counted, CountedWidth) + Cell(difference, DifferenceWidth);

        /// <summary>Right-aligned with at least one leading space (so neighbouring cells never touch).</summary>
        private static string Cell(string text, int width) => text.Length < width ? text.PadLeft(width) : " " + text;
    }
}
