using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TillPOS.Core.Customers;
using TillPOS.Sync.Upload;

namespace TillPOS.Presentation;

public sealed record CustomerBillRow(string Date, string Number, string Amount, string Status);

/// <summary>Customer (F1): find a customer by name, phone or member number (typed, or the app's member card scanned), see what
/// they have bought (bills, paid, on credit; live from ERPNext, or this till's bills when offline) and put them on the bill.</summary>
public sealed class CustomerViewModel : ObservableObject
{
    private readonly TillContext ctx;
    private readonly string? defaultCustomer;
    private string searchText = "";
    private TillCustomer? selected;
    private string message = "";
    private string historyNote = "";
    private string bills = "", total = "", paid = "", unpaid = "", last = "";
    private bool hasHistory;
    private CancellationTokenSource? loading;

    public CustomerViewModel(TillContext ctx, SessionState session)
    {
        this.ctx = ctx;
        try
        {
            defaultCustomer = ctx.Kv.LoadPosSettings(ctx.CounterOf(session).PosProfile)?.Customer;
        }
        catch (Exception)
        {
            defaultCustomer = null;
        }
        ChooseCommand = new RelayCommand(Choose);
        Search();
    }

    public ObservableCollection<TillCustomer> Results { get; } = [];
    public ObservableCollection<CustomerBillRow> RecentBills { get; } = [];
    public RelayCommand ChooseCommand { get; }

    /// <summary>The customer to put on the bill once the dialog closes; null when closed without choosing.</summary>
    public TillCustomer? Chosen { get; private set; }

    /// <summary>The last history load (tests wait for it).</summary>
    public Task HistoryLoaded { get; private set; } = Task.CompletedTask;

    public string Message { get => message; private set => SetProperty(ref message, value); }
    public string HistoryNote { get => historyNote; private set => SetProperty(ref historyNote, value); }
    public bool HasHistory { get => hasHistory; private set => SetProperty(ref hasHistory, value); }
    public string BillsText { get => bills; private set => SetProperty(ref bills, value); }
    public string TotalText { get => total; private set => SetProperty(ref total, value); }
    public string PaidText { get => paid; private set => SetProperty(ref paid, value); }
    public string UnpaidText { get => unpaid; private set => SetProperty(ref unpaid, value); }
    public string LastPurchaseText { get => last; private set => SetProperty(ref last, value); }

    /// <summary>Name, phone (any format or its last digits) or member number; a scanned member card lands here too.</summary>
    public string SearchText
    {
        get => searchText;
        set { if (SetProperty(ref searchText, value)) Search(); }
    }

    public TillCustomer? Selected
    {
        get => selected;
        set
        {
            if (!SetProperty(ref selected, value)) return;
            OnPropertyChanged(nameof(SelectedPhone));
            OnPropertyChanged(nameof(SelectedMember));
            HistoryLoaded = LoadHistoryAsync(value);
        }
    }

    public string SelectedPhone => Selected?.Mobile ?? "";
    public string SelectedMember => Selected?.MemberNo ?? "";

    public void Choose()
    {
        if (Selected is not { } customer) return;
        Chosen = customer;
        Closed?.Invoke();
    }

    /// <summary>Raised when a customer was chosen (the dialog closes).</summary>
    public event Action? Closed;

    private void Search()
    {
        IReadOnlyList<TillCustomer> found;
        try
        {
            found = ctx.Customers?.Search(searchText) ?? [];
        }
        catch (Exception ex)
        {
            found = [];
            Message = $"Could not search the customers: {ex.Message}";
        }
        Results.Clear();
        foreach (var c in found) Results.Add(c);
        if (ctx.Customers is null) Message = "Customers are not available on this till.";
        else if (Results.Count == 0 && searchText.Trim().Length == 0) Message = "No customers on this till yet: they download from ERPNext.";
        else if (Results.Count == 0) Message = CustomerCodes.IsMemberCode(searchText) ? $"No customer has member card {searchText.Trim()}." : "No customer found.";
        else Message = "";
        Selected = Results.FirstOrDefault();
    }

    private async Task LoadHistoryAsync(TillCustomer? customer)
    {
        loading?.Cancel();
        RecentBills.Clear();
        HasHistory = false;
        if (customer is null) { HistoryNote = ""; return; }
        if (customer.Id == defaultCustomer)
        {
            HistoryNote = "The counter's default customer: every bill without a customer goes here.";
            return;
        }

        var mine = new CancellationTokenSource();
        loading = mine;
        HistoryNote = "Loading from ERPNext…";
        CustomerHistory history;
        string note;
        if (ctx.CustomerHistory is { } read)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(mine.Token);
                timeout.CancelAfter(ctx.CustomerHistoryTimeout);
                history = await read(customer.Id, timeout.Token);
                note = "All bills in ERPNext (this till and others, and invoices made in ERPNext).";
            }
            catch (Exception ex)
            {
                if (mine.IsCancellationRequested) return;    // another customer was selected meanwhile
                history = LocalHistory(customer);
                note = $"Offline ({TillPOS.Sync.Customers.CustomerHistoryReader.Why(ex)}): this till's bills only.";
            }
        }
        else
        {
            history = LocalHistory(customer);
            note = "This till's bills only.";
        }
        if (mine.IsCancellationRequested || !ReferenceEquals(customer, Selected)) return;
        Show(history);
        HistoryNote = note;
    }

    private CustomerHistory LocalHistory(TillCustomer customer)
    {
        try
        {
            return CustomerHistory.Of(ctx.Receipts.ForCustomer(customer.Id).Select(r => new CustomerBill(r.ClientId,
                DateOnly.FromDateTime(r.CreatedAt.ToOffset(ErpFormat.ErpOffset).DateTime), r.GrandTotal, 0m,
                r.Kind == TillPOS.Core.Sales.ReceiptKind.Return)), fromThisTillOnly: true);
        }
        catch (Exception)
        {
            return CustomerHistory.Of([], fromThisTillOnly: true);
        }
    }

    private void Show(CustomerHistory h)
    {
        BillsText = h.Bills.ToString(CultureInfo.InvariantCulture);
        TotalText = Format.Money(h.Total);
        PaidText = Format.Money(h.Paid);
        UnpaidText = Format.Money(h.Unpaid);
        LastPurchaseText = h.LastPurchase is { } d ? d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : "—";
        RecentBills.Clear();
        foreach (var b in h.Recent)
            RecentBills.Add(new CustomerBillRow(b.Date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture), b.Number, Format.Money(b.Amount),
                b.IsReturn ? "Return" : b.Unpaid > 0m ? $"Credit {Format.Money(b.Unpaid)}" : "Paid"));
        HasHistory = true;
    }
}
