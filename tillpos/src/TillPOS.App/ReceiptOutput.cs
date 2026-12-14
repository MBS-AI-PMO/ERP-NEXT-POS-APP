using System.IO;
using TillPOS.Core.Sales;
using TillPOS.Core.Shifts;
using TillPOS.Data;
using TillPOS.Presentation;
using TillPOS.Printing;

namespace TillPOS.App;

/// <summary>Prints to the configured thermal printer; with no printer configured (testing) the receipt text is written
/// to a file next to the database instead.</summary>
public sealed class ReceiptOutput(TillSettings settings, CatalogStore store) : IReceiptOutput
{
    /// <summary>A copy written to a file goes next to the original as "{id}-COPY.txt", so the original file is kept.</summary>
    public void Print(Receipt receipt, bool openDrawer, bool copy = false)
    {
        var header = Header();
        if (string.IsNullOrWhiteSpace(settings.PrinterName))
        {
            File.WriteAllLines(Path.Combine(ReceiptsFolder(), receipt.ClientId + (copy ? "-COPY.txt" : ".txt")),
                ReceiptRenderer.TextLines(receipt, header, settings.PaperWidth, copy));
            return;
        }
        RawPrinter.Send(settings.PrinterName, ReceiptRenderer.EscPosBytes(receipt, header, settings.PaperWidth, openDrawer, copy));
    }

    /// <summary>The shift (Z) report; with no printer it is written to "SHIFT-{shift id}.txt" in the receipts folder.</summary>
    public void PrintShiftReport(ShiftOpening opening, ShiftClosing closing, string cashierName, string? approvedBy,
        decimal? firstCountDifference, DeliverySummary? deliveries = null, ShiftReportDetails? details = null)
    {
        var header = Header();
        if (string.IsNullOrWhiteSpace(settings.PrinterName))
        {
            File.WriteAllLines(Path.Combine(ReceiptsFolder(), $"SHIFT-{opening.ClientId}.txt"),
                ShiftReportRenderer.TextLines(opening, closing, header, cashierName, approvedBy, settings.PaperWidth,
                    firstCountDifference, deliveries, details));
            return;
        }
        RawPrinter.Send(settings.PrinterName,
            ShiftReportRenderer.EscPosBytes(opening, closing, header, cashierName, approvedBy, settings.PaperWidth, firstCountDifference, deliveries, details));
    }

    /// <summary>The Day End (Z) report; with no printer it is written to "DAYEND-{time}.txt" ("-COPY" for a reprint) in the receipts folder.</summary>
    public void PrintDayEnd(DayEndReportData data, string runBy, DateTimeOffset ranAt, bool copy = false)
    {
        var header = Header();
        if (string.IsNullOrWhiteSpace(settings.PrinterName))
        {
            File.WriteAllLines(Path.Combine(ReceiptsFolder(), $"DAYEND-{ranAt:yyyyMMddHHmmss}{(copy ? "-COPY" : "")}.txt"),
                ShiftReportRenderer.DayEndTextLines(data, header, runBy, ranAt, settings.PaperWidth, copy));
            return;
        }
        RawPrinter.Send(settings.PrinterName, ShiftReportRenderer.DayEndEscPosBytes(data, header, runBy, ranAt, settings.PaperWidth, copy));
    }

    /// <summary>The delivery slip; with no printer it is written to "DELIVERY-{id}.txt" ("-COPY" for a reprint).</summary>
    public void PrintDelivery(Delivery delivery, bool copy)
    {
        var header = Header();
        if (string.IsNullOrWhiteSpace(settings.PrinterName))
        {
            File.WriteAllLines(Path.Combine(ReceiptsFolder(), $"DELIVERY-{delivery.ClientId}{(copy ? "-COPY" : "")}.txt"),
                ReceiptRenderer.DeliverySlipTextLines(delivery, header, settings.PaperWidth, copy));
            return;
        }
        RawPrinter.Send(settings.PrinterName, ReceiptRenderer.DeliverySlipEscPosBytes(delivery, header, settings.PaperWidth, copy));
    }

    /// <summary>The Reports window's summary; with no printer it is written to "REPORT-{time}.txt" in the receipts folder.</summary>
    public void PrintReportSummary(string title, TillPOS.Core.Reports.ReportFilter filter, TillPOS.Core.Reports.ReportSummary summary, int deliveriesUnpaid, decimal deliveriesUnpaidWorth, string printedBy)
    {
        var header = Header();
        var at = DateTimeOffset.Now;
        if (string.IsNullOrWhiteSpace(settings.PrinterName))
        {
            File.WriteAllLines(Path.Combine(ReceiptsFolder(), $"REPORT-{at:yyyyMMddHHmmss}.txt"),
                ReportSummaryRenderer.TextLines(title, filter, summary, deliveriesUnpaid, deliveriesUnpaidWorth, printedBy, header, at, settings.PaperWidth));
            return;
        }
        RawPrinter.Send(settings.PrinterName, ReportSummaryRenderer.EscPosBytes(title, filter, summary, deliveriesUnpaid, deliveriesUnpaidWorth, printedBy, header, at, settings.PaperWidth));
    }

    private string ReceiptsFolder()
    {
        var folder = Path.Combine(Path.GetDirectoryName(settings.DbPath)!, "receipts");
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>The receipt header printed on every bill (also used by the on-screen invoice).</summary>
    public ReceiptHeader Header()
    {
        var pos = store.LoadPosSettings() ?? throw new InvalidOperationException("POS settings are not downloaded yet.");
        var cardModes = settings.EffectiveCounters().Select(c => c.CardMode).Where(m => !string.IsNullOrWhiteSpace(m)).ToList();
        return new ReceiptHeader(pos.CompanyName, FirstNonBlank(pos.AddressText, settings.ShopAddress), FirstNonBlank(pos.TaxId, settings.Trn),
            $"Till {settings.TillNumber}", settings.ReceiptFooter, FirstNonBlank(null, settings.ShopPhone), SampleQr: settings.SampleQr,
            CardModes: cardModes.Count > 0 ? cardModes : null);
    }

    /// <summary>ERPNext's value, else the settings fallback; blank counts as missing (a blank TRN prints no TRN line and no real
    /// QR; with SampleQr set it prints the marked sample QR instead).</summary>
    private static string? FirstNonBlank(string? erp, string? fallback) =>
        !string.IsNullOrWhiteSpace(erp) ? erp : !string.IsNullOrWhiteSpace(fallback) ? fallback : null;
}
