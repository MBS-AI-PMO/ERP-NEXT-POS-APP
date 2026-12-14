using TillPOS.Core.Catalog;
using TillPOS.Core.Sales;
using TillPOS.Core.Security;
using TillPOS.Core.Shifts;
using TillPOS.Data;
using TillPOS.Sync.Upload;

namespace TillPOS.Presentation;

public interface INavigator
{
    void Show(object viewModel);
}

public interface IDialogs
{
    Task<string?> AskPinAsync(string title, string reason);
    Task<decimal?> AskNumberAsync(string title, string prompt);
    void Info(string message);

    /// <summary>Shows the saved bill (modal) with the print error, if any. <paramref name="reprint"/> prints it again without
    /// opening the drawer and returns an error message or null. Returns the barcode when a scan closed the popup, otherwise null.</summary>
    string? ShowReceipt(Receipt receipt, string? printError, Func<string?> reprint, bool copy = false, bool reprinted = false);

    /// <summary>Shows the till setup (printer, paper, till number, invoice preview, counters, upload mode). Returns true when the
    /// settings were saved (the app then restarts to use them). When the upload mode was changed, <paramref name="uploadModeChanged"/>
    /// (old mode, new mode) runs before the restart, so it can be logged and the switch to Live prepared; when it returns false
    /// (or fails) the old upload mode is saved back. With <paramref name="shiftOpen"/> the money decimals cannot be changed.</summary>
    Task<bool> ShowSetupAsync(Func<UploadMode, UploadMode, Task<bool>> uploadModeChanged, bool shiftOpen = false);

    /// <summary>A yes/no question (No is the default). Returns true for Yes.</summary>
    bool Confirm(string title, string message);

    /// <summary>Shows a read-only text (e.g. a document's JSON) until closed.</summary>
    void ShowText(string title, string text);

    /// <summary>Asks for a line of text; null when cancelled.</summary>
    Task<string?> AskTextAsync(string title, string prompt);

    /// <summary>Shows the price check (modal). Returns what "Add to bill" should add (<see cref="PriceCheckViewModel.AddToBill"/>),
    /// or null when it was closed without adding.</summary>
    PriceCheckPick? ShowPriceCheck(PriceCheckViewModel vm);

    /// <summary>Shows the Sync status window (modal, read-only). Returns true when "Open Upload problems (supervisor)" was pressed.</summary>
    bool ShowSyncStatus(SyncStatusViewModel vm);

    /// <summary>Shows the held bills (modal). Returns the id of the bill to recall, or null.</summary>
    string? ShowHeldBills(HeldBillsViewModel vm);

    /// <summary>Shows today's bills on this till (modal), to view or reprint a copy.</summary>
    void ShowTodaysBills(TodaysBillsViewModel vm);

    /// <summary>Customer search (modal). Returns the customer to put on the bill, or null when closed without choosing.</summary>
    TillPOS.Core.Customers.TillCustomer? ShowCustomer(CustomerViewModel vm);

    /// <summary>Shows the Reports window (non-modal, one at a time), so selling goes on while it is open. When one is open
    /// already, it is brought to the front and <paramref name="vm"/> is closed (dropped, nothing left running). Closing the
    /// window closes its view model (<see cref="ReportsViewModel.Close"/>).</summary>
    void ShowReports(ReportsViewModel vm);

    /// <summary>When the Reports window is open: brings it to the front and returns true (no PIN is asked, nothing is loaded);
    /// false when none is open.</summary>
    bool BringReportsToFront();

    /// <summary>Opens a folder in Windows Explorer (the Reports window's "Open folder"), creating it when needed.</summary>
    void OpenFolder(string folder);
}

/// <summary>The outcome of fetching changed prices: Online = ERPNext answered; ChangedPrices = price rows that changed;
/// LastSync = when prices were last downloaded (shown when offline).</summary>
public sealed record PriceRefresh(bool Online, int ChangedPrices, DateTimeOffset? LastSync);

public interface IClock
{
    DateTimeOffset Now { get; }
}

public interface IReceiptOutput
{
    /// <summary>Prints the receipt; throws if the printer fails (the bill is already saved). <paramref name="copy"/> marks a
    /// reprint ("*** COPY ***").</summary>
    void Print(Receipt receipt, bool openDrawer, bool copy = false);

    /// <summary>Prints the shift report; throws if the printer fails (the shift is already closed). Never opens the drawer.
    /// <paramref name="approvedBy"/> is the supervisor who approved the close; <paramref name="firstCountDifference"/> is a
    /// first count's cash difference to print (null: none; the blind close has no recount); <paramref name="details"/> adds the
    /// end-of-shift sections (sales, payments, departments, cashiers, holds and voids); null prints the short report.</summary>
    void PrintShiftReport(ShiftOpening opening, ShiftClosing closing, string cashierName, string? approvedBy, decimal? firstCountDifference,
        DeliverySummary? deliveries = null, ShiftReportDetails? details = null);

    /// <summary>Prints the Day End (Z) report; throws if the printer fails (it is already saved). Never opens the drawer.
    /// <paramref name="copy"/> marks a reprint.</summary>
    void PrintDayEnd(DayEndReportData data, string runBy, DateTimeOffset ranAt, bool copy = false);

    /// <summary>Prints a delivery's NOT PAID slip (<paramref name="copy"/>: a reprint); never opens the drawer; throws if the printer fails.</summary>
    void PrintDelivery(Delivery delivery, bool copy);

    /// <summary>Prints the Reports window's Summary for its filters, like the Z report, with the deliveries still unpaid at the end
    /// of the period (count and worth); never opens the drawer; throws if the printer fails.</summary>
    void PrintReportSummary(string title, TillPOS.Core.Reports.ReportFilter filter, TillPOS.Core.Reports.ReportSummary summary, int deliveriesUnpaid, decimal deliveriesUnpaidWorth, string printedBy);
}

/// <summary>Everything the view models need from the rest of the till, assembled once by the app.</summary>
/// <param name="Counters">The counters a shift can be opened at (at least one); the first is the default counter.</param>
/// <param name="NewSaleContextFor">A sale context for a counter's POS Profile (its price list, warehouse, taxes and rounding);
/// throws when that counter's POS settings are not on the till.</param>
public sealed record TillContext(
    int TillNumber,
    IReadOnlyList<CounterSettings> Counters,
    Func<string, SaleContext> NewSaleContextFor,
    Func<string, IReadOnlyList<Item>> Search,
    Authenticator Authenticator,
    PinAttemptLimiter LoginLimiter,
    PinAttemptLimiter SupervisorLimiter,
    ShiftStore Shifts,
    ReceiptStore Receipts,
    ApprovalStore Approvals,
    CatalogStore Kv,
    IClock Clock,
    IReceiptOutput Output,
    INavigator Navigator,
    IDialogs Dialogs,
    bool ShowReceiptPreview,
    HeldCartStore Held)
{
    public CounterSettings DefaultCounter => Counters[0];

    /// <summary>The recent bills of the other tills, downloaded from ERPNext (cross-till returns); null = none.</summary>
    public RemoteReceiptStore? RemoteReceipts { get; init; }

    /// <summary>Re-reads from ERPNext what was returned against another till's bill, just before it is refunded here; null = the
    /// check is not possible (treated as offline).</summary>
    public TillPOS.Sync.IRemoteReturnsCheck? RemoteReturnsCheck { get; init; }

    /// <summary>The synced Sales Taxes and Charges Template by name (for previews built like the uploader's); none by default.</summary>
    public Func<string, SalesTaxTemplate?> TaxTemplates { get; init; } = _ => null;

    /// <summary>Fetches the prices changed in ERPNext right now ("Update prices (F10)"); null where there is no ERPNext.</summary>
    public Func<Task<PriceRefresh>>? RefreshPrices { get; init; }

    /// <summary>Delivery bills kept on this till until paid.</summary>
    public required DeliveryStore Deliveries { get; init; }

    /// <summary>The Day End reports, and the closed shifts waiting for the next one.</summary>
    public required DayEndStore DayEnds { get; init; }

    /// <summary>The till's copy of ERPNext's customers; null = none (customer search is then unavailable).</summary>
    public TillPOS.Core.Customers.ICustomerDirectory? Customers { get; init; }

    /// <summary>Reads a customer's bills from ERPNext (all tills and invoices made in ERPNext); null = only this till's bills.</summary>
    public Func<string, CancellationToken, Task<TillPOS.Core.Customers.CustomerHistory>>? CustomerHistory { get; init; }

    /// <summary>Checks a credit sale against the customer's credit limit in ERPNext (customer id, bill total); null = no ERPNext,
    /// so credit sales are refused.</summary>
    public Func<string, decimal, CancellationToken, Task<TillPOS.Sync.Customers.CreditDecision>>? CreditCheck { get; init; }

    /// <summary>Reads the invoices ERPNext holds for this till (till id such as "TILL2", from, to) for the Reports window's
    /// ERPNext match, read-only; null = no ERPNext (the match tab says it is not available).</summary>
    public Func<string, DateOnly, DateOnly, CancellationToken, Task<IReadOnlyList<TillPOS.Core.Reports.ErpBill>>>? ErpMatch { get; init; }

    /// <summary>Writes the Reports window's Excel files; null = export is not available.</summary>
    public TillPOS.Core.Reports.IReportExporter? ReportExporter { get; init; }

    /// <summary>How long a credit sale waits for ERPNext's credit check before it is refused (offline).</summary>
    public TimeSpan CreditCheckTimeout { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>How long the customer screen waits for ERPNext before showing this till's bills instead.</summary>
    public TimeSpan CustomerHistoryTimeout { get; init; } = TimeSpan.FromSeconds(6);

    /// <summary>The counter the session's shift belongs to (the default counter when no shift is open). It comes from the
    /// shift, so it cannot change until the shift is closed.</summary>
    public CounterSettings CounterOf(SessionState session) =>
        session.Shift is { } shift ? CounterSettings.ForShift(Counters, shift) : DefaultCounter;

    /// <summary>A sale context for the session's counter.</summary>
    public SaleContext SaleContextFor(SessionState session) => NewSaleContextFor(CounterOf(session).PosProfile);
}
