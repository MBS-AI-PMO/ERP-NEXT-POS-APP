using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TillPOS.Core.Sales;
using TillPOS.Core.Shifts;
using TillPOS.Sync.Upload;

namespace TillPOS.Presentation;

public sealed record TodaysBillRow(string ClientId, string Time, string Kind, string Cashier, string Amount, string PaidBy);

/// <summary>Today's bills on this till (Ctrl+B): any cashier can look one up and reprint a copy for a customer. A reprint is
/// marked COPY, never opens the drawer, and is counted on the shift and Day End reports. Nothing can be changed from here.
/// "Today" is the shop's date (ERPNext's time zone), whatever the till PC's clock is set to.</summary>
public sealed class TodaysBillsViewModel : ObservableObject
{
    private readonly TillContext ctx;
    private readonly SessionState session;
    private readonly List<Receipt> today = [];
    private TodaysBillRow? selected;
    private string searchText = "";
    private string message = "";

    public TodaysBillsViewModel(TillContext ctx, SessionState session)
    {
        this.ctx = ctx;
        this.session = session;
        ViewSelectedCommand = new RelayCommand(ViewSelected);
        ReprintSelectedCommand = new RelayCommand(ReprintSelected);
        try
        {
            var now = ctx.Clock.Now.ToOffset(ErpFormat.ErpOffset);
            today.AddRange(ctx.Receipts.Since(new DateTimeOffset(now.Date, ErpFormat.ErpOffset)));
        }
        catch (Exception ex)
        {
            Message = $"Could not read today's bills: {ex.Message}";
        }
        Filter();
    }

    public ObservableCollection<TodaysBillRow> Bills { get; } = [];
    public TodaysBillRow? Selected { get => selected; set => SetProperty(ref selected, value); }
    public string Message { get => message; private set => SetProperty(ref message, value); }
    public RelayCommand ViewSelectedCommand { get; }
    public RelayCommand ReprintSelectedCommand { get; }

    /// <summary>Filters by bill number or amount as it is typed (a scanned bill barcode is its number).</summary>
    public string SearchText
    {
        get => searchText;
        set { if (SetProperty(ref searchText, value)) Filter(); }
    }

    private void Filter()
    {
        var text = searchText.Trim();
        Bills.Clear();
        foreach (var receipt in today)
        {
            var row = Row(receipt);
            if (text.Length == 0 || row.ClientId.Contains(text, StringComparison.OrdinalIgnoreCase) || row.Amount.Contains(text, StringComparison.Ordinal))
                Bills.Add(row);
        }
        Selected = Bills.FirstOrDefault();
    }

    private static TodaysBillRow Row(Receipt r) => new(
        r.ClientId,
        r.CreatedAt.ToString("HH:mm", CultureInfo.InvariantCulture),   // as printed on the bill
        r.Kind == ReceiptKind.Return ? "Return" : r.IsDelivery ? "Delivery" : "Sale",
        string.IsNullOrWhiteSpace(r.CashierName) ? r.Cashier : r.CashierName!,
        Format.Money(r.UsesErpRoundedTotal ? r.RoundedTotal : r.GrandTotal),
        r.IsCredit ? $"On credit: {r.CustomerName ?? r.Customer}" : string.Join(" + ", r.Payments.Select(p => p.ModeOfPayment)));

    private Receipt? SelectedReceipt() => Selected is { } row ? today.FirstOrDefault(r => r.ClientId == row.ClientId) : null;

    /// <summary>Shows the bill as a copy; its "Print again" reprints. A barcode scanned over the popup only closes it.</summary>
    private void ViewSelected()
    {
        if (SelectedReceipt() is not { } receipt) return;
        ctx.Dialogs.ShowReceipt(receipt, null, () => Reprint(receipt), copy: true);
    }

    private void ReprintSelected()
    {
        if (SelectedReceipt() is not { } receipt) return;
        Message = Reprint(receipt) is { } error ? $"Reprint of {receipt.ClientId} failed: {error}" : $"Reprinted {receipt.ClientId} (copy)";
    }

    /// <summary>Prints a copy and counts it; returns the error, or null.</summary>
    private string? Reprint(Receipt receipt)
    {
        try
        {
            ctx.Output.Print(receipt, openDrawer: false, copy: true);
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
        if (session.Shift is { } shift)
        {
            try
            {
                ctx.Shifts.LogEvent(new ShiftEvent(shift.ClientId, ShiftEventKind.Reprint, session.Cashier?.Name ?? "", ctx.Clock.Now));
            }
            catch (Exception)
            {
                // Only the report's count is affected.
            }
        }
        return null;
    }
}
