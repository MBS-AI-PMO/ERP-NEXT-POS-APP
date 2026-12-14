using TillPOS.Core.Sales;
using TillPOS.Core.Shifts;
using TillPOS.Presentation;
using TillPOS.Sync.Upload;

namespace TillPOS.Tests.Presentation;

/// <summary>The ERPNext check of another till's bill: succeeds (and changes nothing) unless <see cref="OnRefresh"/> says otherwise
/// (return false = not in ERPNext; throw = offline).</summary>
public sealed class FakeRemoteReturnsCheck : TillPOS.Sync.IRemoteReturnsCheck
{
    public Func<string, bool>? OnRefresh { get; set; }
    public List<string> Checked { get; } = [];

    public Task<bool> RefreshAsync(string erpName, CancellationToken ct)
    {
        Checked.Add(erpName);
        return Task.FromResult(OnRefresh?.Invoke(erpName) ?? true);
    }
}

public sealed class FakeDialogs : IDialogs
{
    public Queue<string?> Pins { get; } = new();
    public Queue<decimal?> Numbers { get; } = new();
    public List<string> Infos { get; } = [];
    public int PinRequests { get; private set; }
    public List<(Receipt Receipt, string? PrintError)> Receipts { get; } = [];
    public Queue<string?> ReceiptScans { get; } = new();
    public Func<string?>? LastReprint { get; private set; }
    public int SetupRequests { get; private set; }
    public Queue<bool> SetupResults { get; } = new();

    /// <summary>Plays the price-check dialog: gets the view model, returns the pick (default: closed without adding).</summary>
    public Func<PriceCheckViewModel, PriceCheckPick?> OnPriceCheck { get; set; } = _ => null;
    public int PriceCheckRequests { get; private set; }

    /// <summary>Plays the held-bills dialog: gets the view model, returns the id to recall (default: closed).</summary>
    public Func<HeldBillsViewModel, string?> OnHeldBills { get; set; } = _ => null;

    /// <summary>Plays today's bills dialog: gets the view model.</summary>
    public Action<TodaysBillsViewModel> OnTodaysBills { get; set; } = _ => { };
    public void ShowTodaysBills(TodaysBillsViewModel vm) => OnTodaysBills(vm);

    /// <summary>Plays the customer dialog: gets the view model, returns the customer chosen (default: closed without choosing).</summary>
    public Func<CustomerViewModel, TillPOS.Core.Customers.TillCustomer?> OnCustomer { get; set; } = _ => null;
    public TillPOS.Core.Customers.TillCustomer? ShowCustomer(CustomerViewModel vm) => OnCustomer(vm);
    public int HeldBillsRequests { get; private set; }

    /// <summary>When set, the next PIN prompt stays open until the test completes this (then it is cleared).</summary>
    public TaskCompletionSource<string?>? PendingPin { get; set; }

    public Task<string?> AskPinAsync(string title, string reason)
    {
        PinRequests++;
        if (PendingPin is { } pending) { PendingPin = null; return pending.Task; }
        return Task.FromResult(Pins.Count > 0 ? Pins.Dequeue() : null);
    }

    public Task<decimal?> AskNumberAsync(string title, string prompt) => Task.FromResult(Numbers.Count > 0 ? Numbers.Dequeue() : null);
    public void Info(string message) => Infos.Add(message);

    /// <summary>How each popup was shown, in order: marked COPY, and opened by "Reprint last".</summary>
    public List<(bool Copy, bool Reprinted)> ReceiptPopups { get; } = [];

    public string? ShowReceipt(Receipt receipt, string? printError, Func<string?> reprint, bool copy = false, bool reprinted = false)
    {
        Receipts.Add((receipt, printError));
        ReceiptPopups.Add((copy, reprinted));
        LastReprint = reprint;
        return ReceiptScans.Count > 0 ? ReceiptScans.Dequeue() : null;
    }

    /// <summary>The upload-mode change the next setup reports (null: none).</summary>
    public (UploadMode From, UploadMode To)? SetupUploadChange { get; set; }

    /// <summary>What the upload-mode callback answered last (false: the old mode would be saved back).</summary>
    public bool? SetupUploadAccepted { get; private set; }

    /// <summary>Whether a shift was open when Settings was last shown.</summary>
    public bool? SetupShiftOpen { get; private set; }

    public async Task<bool> ShowSetupAsync(Func<UploadMode, UploadMode, Task<bool>> uploadModeChanged, bool shiftOpen = false)
    {
        SetupRequests++;
        SetupShiftOpen = shiftOpen;
        if (SetupUploadChange is { } change) SetupUploadAccepted = await uploadModeChanged(change.From, change.To);
        return SetupResults.Count > 0 && SetupResults.Dequeue();
    }

    /// <summary>Answers to yes/no questions (none left: No); the questions asked.</summary>
    public Queue<bool> ConfirmAnswers { get; } = new();
    public List<string> Confirms { get; } = [];

    public List<(string Title, string Text)> Texts { get; } = [];

    /// <summary>Answers to text prompts (none left: cancelled); the prompts asked.</summary>
    public Queue<string?> TextAnswers { get; } = new();
    public List<string> TextPrompts { get; } = [];

    public Task<string?> AskTextAsync(string title, string prompt)
    {
        TextPrompts.Add(prompt);
        return Task.FromResult(TextAnswers.Count > 0 ? TextAnswers.Dequeue() : null);
    }
    public void ShowText(string title, string text) => Texts.Add((title, text));

    public bool Confirm(string title, string message)
    {
        Confirms.Add(message);
        return ConfirmAnswers.Count > 0 && ConfirmAnswers.Dequeue();
    }

    /// <summary>Plays the Sync status window: gets the view model, returns true when "Open Upload problems" was pressed.</summary>
    public Func<SyncStatusViewModel, bool> OnSyncStatus { get; set; } = _ => false;

    public bool ShowSyncStatus(SyncStatusViewModel vm) => OnSyncStatus(vm);

    public PriceCheckPick? ShowPriceCheck(PriceCheckViewModel vm)
    {
        PriceCheckRequests++;
        return OnPriceCheck(vm);
    }

    /// <summary>The Reports windows shown, in order; the folders opened.</summary>
    public List<ReportsViewModel> Reports { get; } = [];
    public List<string> OpenedFolders { get; } = [];
    public void ShowReports(ReportsViewModel vm) => Reports.Add(vm);

    /// <summary>True: a Reports window counts as open (set by a test); the times it was brought to the front.</summary>
    public bool ReportsOpen { get; set; }
    public int ReportsBroughtToFront { get; private set; }

    public bool BringReportsToFront()
    {
        if (!ReportsOpen) return false;
        ReportsBroughtToFront++;
        return true;
    }
    public void OpenFolder(string folder) => OpenedFolders.Add(folder);

    public string? ShowHeldBills(HeldBillsViewModel vm)
    {
        HeldBillsRequests++;
        return OnHeldBills(vm);
    }
}

public sealed class FakeNavigator : INavigator
{
    public object? Current { get; private set; }
    public void Show(object viewModel) => Current = viewModel;
}

public sealed class FakeClock(DateTimeOffset start) : IClock
{
    public DateTimeOffset Now { get; set; } = start;
}

public sealed class FakeOutput : IReceiptOutput
{
    public List<(Receipt Receipt, bool OpenDrawer, bool Copy)> Printed { get; } = [];
    public bool Fail { get; set; }
    public Action? OnPrint { get; set; }

    public void Print(Receipt receipt, bool openDrawer, bool copy = false)
    {
        OnPrint?.Invoke();
        if (Fail) throw new InvalidOperationException("Printer offline");
        Printed.Add((receipt, openDrawer, copy));
    }

    public List<(ShiftOpening Opening, ShiftClosing Closing, string CashierName, string? ApprovedBy, decimal? FirstCountDifference, DeliverySummary? Deliveries)>
        ShiftReports { get; } = [];

    public void PrintShiftReport(ShiftOpening opening, ShiftClosing closing, string cashierName, string? approvedBy,
        decimal? firstCountDifference, DeliverySummary? deliveries = null, ShiftReportDetails? details = null)
    {
        if (Fail) throw new InvalidOperationException("Printer offline");
        ShiftReports.Add((opening, closing, cashierName, approvedBy, firstCountDifference, deliveries));
        ShiftDetails.Add(details);
    }

    public List<ShiftReportDetails?> ShiftDetails { get; } = [];

    public List<(DayEndReportData Data, string RunBy, DateTimeOffset RanAt, bool Copy)> DayEnds { get; } = [];

    public void PrintDayEnd(DayEndReportData data, string runBy, DateTimeOffset ranAt, bool copy = false)
    {
        if (Fail) throw new InvalidOperationException("Printer offline");
        DayEnds.Add((data, runBy, ranAt, copy));
    }

    public List<(Delivery Delivery, bool Copy)> Deliveries { get; } = [];

    public void PrintDelivery(Delivery delivery, bool copy)
    {
        OnPrint?.Invoke();
        if (Fail) throw new InvalidOperationException("Printer offline");
        Deliveries.Add((delivery, copy));
    }

    public List<(string Title, TillPOS.Core.Reports.ReportFilter Filter, TillPOS.Core.Reports.ReportSummary Summary, int DeliveriesUnpaid,
        decimal DeliveriesUnpaidWorth, string PrintedBy)> ReportSummaries { get; } = [];

    public void PrintReportSummary(string title, TillPOS.Core.Reports.ReportFilter filter, TillPOS.Core.Reports.ReportSummary summary, int deliveriesUnpaid, decimal deliveriesUnpaidWorth, string printedBy)
    {
        if (Fail) throw new InvalidOperationException("Printer offline");
        ReportSummaries.Add((title, filter, summary, deliveriesUnpaid, deliveriesUnpaidWorth, printedBy));
    }
}
