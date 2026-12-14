using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TillPOS.Core.Catalog;
using TillPOS.Core.Reports;
using TillPOS.Core.Sales;
using TillPOS.Core.Security;
using TillPOS.Core.Shifts;

namespace TillPOS.Presentation;

/// <summary>A row of the Shifts tab: the shift as closed, and who closed it (name, else id; null when open or closed before 1.2.0).</summary>
public sealed record ShiftLine(ShiftRow Row, string? ClosedBy);

/// <summary>The Reports window (supervisor only): this till's own bills, read-only, filtered by period, cashier, counter and
/// payment type. Every query runs in the background, so the sale screen never waits. Only one database read runs at a time: a
/// new request cancels the one running (checked on every row read) and waits for it to stop before it reads. The bills of the
/// period are kept (slimmed, <see cref="ReportBills"/>), so a change of cashier, counter, payment or grouping is worked out
/// again in memory without reading the database; a new From or To, or Refresh, reads again. <see cref="Close"/> (the window
/// closing) cancels everything. Nothing here writes to a bill, a shift or ERPNext; the ERPNext match only reads, and only when
/// asked, at most <see cref="ErpMatch.MaxDays"/> days at a time.</summary>
public sealed class ReportsViewModel : ObservableObject
{
    public static readonly IReadOnlyList<string> PresetNames =
        ["Today", "Yesterday", "This week", "Last week", "This month", "Last month", "Since the start"];

    public const string SummaryReport = "Summary";
    public const string TypeReport = "Sales by type";
    public const string PeriodReport = "By period";
    public const string CashierReport = "By cashier";
    public const string ShiftsReport = "Shifts";
    public const string ItemReport = "Item movement";
    public const string DepartmentReport = "Departments";
    public const string CreditReport = "Credit customers";
    public const string ActivityReport = "Activity";
    public const string MatchReport = "ERPNext match";
    public const string AllReports = "All reports";

    public static readonly IReadOnlyList<string> ReportNames =
        [SummaryReport, TypeReport, PeriodReport, CashierReport, ShiftsReport, ItemReport, DepartmentReport, CreditReport, ActivityReport, MatchReport];

    private static readonly TimeSpan ShopOffset = TimeSpan.FromHours(4);

    private readonly TillContext ctx;
    private readonly Cashier supervisor;
    private readonly Func<DateTimeOffset> now;
    private readonly IReportExporter exporter;
    private CancellationTokenSource? loadCts;
    private CancellationTokenSource? matchCts;
    private bool started;
    private bool holdRefresh;
    private bool closed;
    private Task dbWork = Task.CompletedTask;
    private RangeData? range;
    private int rangeReads;

    private DateOnly from;
    private DateOnly to;
    private string? cashier;
    private string? counter;
    private PaymentFilter payment;
    private ReportGrouping grouping;
    private string selectedReport = SummaryReport;
    private string itemSearch = "";
    private string? department;
    private bool isLoading;
    private string message = "";
    private string? savedPath;
    private Task loadTask = Task.CompletedTask;
    private ReportFilter? loadedFilter;
    private IReadOnlyList<ItemRow> allItems = [];

    private ReportSummary? summary;
    private int deliveriesUnpaidCount;
    private decimal deliveriesUnpaidWorth;
    private IReadOnlyList<TypeRow> typeRows = [];
    private TypeRow? typeTotals;
    private IReadOnlyList<PeriodRow> periodRows = [];
    private IReadOnlyList<CashierRow> cashierRows = [];
    private IReadOnlyList<ShiftLine> shiftRows = [];
    private (DateOnly From, DateOnly To)? matchPeriod;
    private IReadOnlyList<ItemRow> itemRows = [];
    private IReadOnlyList<string> departmentNames = [];
    private IReadOnlyList<NamedTotal> departmentRows = [];
    private IReadOnlyList<CreditCustomerRow> creditRows = [];
    private IReadOnlyList<ActivityRow> activityRows = [];
    private IReadOnlyList<MatchRow> matchRows = [];
    private IReadOnlyList<string> cashiers = [];
    private IReadOnlyList<string> counters = [];

    public ReportsViewModel(TillContext ctx, Cashier supervisor, Func<DateTimeOffset> now, IReportExporter exporter)
    {
        this.ctx = ctx;
        this.supervisor = supervisor;
        this.now = now;
        this.exporter = exporter;
        from = to = SalesReports.DayOf(now());
        RefreshCommand = new RelayCommand(Refresh);
        ApplyPresetCommand = new AsyncRelayCommand<string>(ApplyPresetAsync);
        LoadMatchCommand = new AsyncRelayCommand(LoadMatchAsync);
        ExportCommand = new AsyncRelayCommand(() => ExportAsync(SelectedReport));
        ExportAllCommand = new AsyncRelayCommand(() => ExportAsync(AllReports));
        PrintSummaryCommand = new RelayCommand(PrintSummary);
        OpenFolderCommand = new RelayCommand(OpenFolder);
    }

    /// <summary>Asks for a supervisor PIN (whoever is logged in), logs the opening as <see cref="ApprovalAction.ReportsOpened"/>,
    /// and shows the Reports window with today's figures loading. A wrong or no PIN shows nothing.</summary>
    public static async Task OpenAsync(TillContext ctx, SessionState session)
    {
        // Already open: brought to the front as it is (no PIN, no second view model, nothing loaded again).
        if (ctx.Dialogs.BringReportsToFront()) return;
        var gate = new SupervisorGate(ctx, session);
        if (await gate.ApproveBySupervisorAsync(ApprovalAction.ReportsOpened, "Open reports") is not { } supervisor) return;
        var vm = new ReportsViewModel(ctx, supervisor, () => ctx.Clock.Now, ctx.ReportExporter ?? NoExporter.Instance);
        vm.Refresh();
        ctx.Dialogs.ShowReports(vm);
    }

    // ---- Filters -------------------------------------------------------------------------------------------------------

    public DateOnly From { get => from; set { if (SetProperty(ref from, value)) FilterChanged(); } }
    public DateOnly To { get => to; set { if (SetProperty(ref to, value)) FilterChanged(); } }

    /// <summary>One cashier (as in <see cref="Cashiers"/>), or null for all.</summary>
    public string? Cashier { get => cashier; set { if (SetProperty(ref cashier, value)) FilterChanged(); } }

    /// <summary>One counter (as in <see cref="Counters"/>), or null for all.</summary>
    public string? Counter { get => counter; set { if (SetProperty(ref counter, value)) FilterChanged(); } }

    public PaymentFilter Payment { get => payment; set { if (SetProperty(ref payment, value)) FilterChanged(); } }
    public ReportGrouping Grouping { get => grouping; set { if (SetProperty(ref grouping, value)) FilterChanged(); } }

    public ReportFilter Filter => new(From, To, Cashier, Counter, Payment, Grouping);

    public IReadOnlyList<string> Presets => PresetNames;
    public IReadOnlyList<string> Reports => ReportNames;

    /// <summary>The tab on screen (one of <see cref="Reports"/>): what Export saves.</summary>
    public string SelectedReport { get => selectedReport; set => SetProperty(ref selectedReport, value); }

    /// <summary>The cashiers and counters with bills in the period (whatever the cashier and counter filters).</summary>
    public IReadOnlyList<string> Cashiers { get => cashiers; private set => SetProperty(ref cashiers, value); }
    public IReadOnlyList<string> Counters { get => counters; private set => SetProperty(ref counters, value); }

    public string DeliveriesNote => "Deliveries ignore the payment filter.";

    public string DayNote =>
        "A day is the shop date of each bill, so a day's figures differ from a Z report for a shift that ran past midnight (see Shifts). Weeks run Monday to Sunday.";

    public string PaymentNote => "The payment filter does not apply to Shifts and Activity.";

    public const string MatchTooLong = "The ERPNext check covers up to 62 days at a time — choose a shorter period";

    public string MatchNote =>
        "Needs internet. Reads ERPNext only, never writes, up to 62 days at a time. Compares all of this till's bills day by day (the cashier, counter and payment filters do not apply). Totals are before cash rounding; the till's rounding is its own column. \"Change not recorded\" counts bills whose change ERPNext did not record. A day with a shift still open shows its bills as not consolidated until the shift closes. Rows with a difference are highlighted.";

    // ---- Results -------------------------------------------------------------------------------------------------------

    /// <summary>The period's totals; under a payment filter its money shows only that payment type.</summary>
    public ReportSummary? Summary { get => summary; private set => SetProperty(ref summary, value); }

    /// <summary>Deliveries made by the end of the period and still unpaid then (they ignore the payment filter).</summary>
    public int DeliveriesUnpaidCount { get => deliveriesUnpaidCount; private set => SetProperty(ref deliveriesUnpaidCount, value); }
    public decimal DeliveriesUnpaidWorth { get => deliveriesUnpaidWorth; private set => SetProperty(ref deliveriesUnpaidWorth, value); }

    public IReadOnlyList<TypeRow> TypeRows { get => typeRows; private set => SetProperty(ref typeRows, value); }

    /// <summary>Sales by type for the whole range: every column summed, except the deliveries still unpaid, which are the last
    /// period's (the figure at the end of the range).</summary>
    public TypeRow? TypeTotals { get => typeTotals; private set => SetProperty(ref typeTotals, value); }

    public IReadOnlyList<PeriodRow> PeriodRows { get => periodRows; private set => SetProperty(ref periodRows, value); }
    public IReadOnlyList<CashierRow> CashierRows { get => cashierRows; private set => SetProperty(ref cashierRows, value); }
    /// <summary>Every shift with a bill in the period (by the cashier, counter and period filters, not the payment filter).</summary>
    public IReadOnlyList<ShiftLine> ShiftRows { get => shiftRows; private set => SetProperty(ref shiftRows, value); }

    /// <summary>The item movement, narrowed by <see cref="ItemSearch"/> and <see cref="Department"/>.</summary>
    public IReadOnlyList<ItemRow> ItemRows { get => itemRows; private set => SetProperty(ref itemRows, value); }

    /// <summary>Name or code contains this text (any case); blank = all.</summary>
    public string ItemSearch { get => itemSearch; set { if (SetProperty(ref itemSearch, value ?? "")) FilterItems(); } }

    /// <summary>One department (as in <see cref="DepartmentNames"/>), or null for all.</summary>
    public string? Department { get => department; set { if (SetProperty(ref department, value)) FilterItems(); } }

    public IReadOnlyList<string> DepartmentNames { get => departmentNames; private set => SetProperty(ref departmentNames, value); }
    public IReadOnlyList<NamedTotal> DepartmentRows { get => departmentRows; private set => SetProperty(ref departmentRows, value); }
    public IReadOnlyList<CreditCustomerRow> CreditRows { get => creditRows; private set => SetProperty(ref creditRows, value); }
    public IReadOnlyList<ActivityRow> ActivityRows { get => activityRows; private set => SetProperty(ref activityRows, value); }
    public IReadOnlyList<MatchRow> MatchRows { get => matchRows; private set => SetProperty(ref matchRows, value); }

    public bool IsLoading { get => isLoading; private set => SetProperty(ref isLoading, value); }
    public string Message { get => message; private set => SetProperty(ref message, value); }

    /// <summary>The full path of the last Excel file saved, or null.</summary>
    public string? SavedPath { get => savedPath; private set => SetProperty(ref savedPath, value); }

    /// <summary>The load in progress (or the last one); tests await it.</summary>
    public Task LoadTask { get => loadTask; private set => SetProperty(ref loadTask, value); }

    /// <summary>Test hook: runs on the background thread just before the queries.</summary>
    internal Func<CancellationToken, Task>? BeforeQuery { get; set; }

    /// <summary>How many times the period's bills were read from the database (tests).</summary>
    internal int RangeReads => Volatile.Read(ref rangeReads);

    public RelayCommand RefreshCommand { get; }
    public AsyncRelayCommand<string> ApplyPresetCommand { get; }
    public AsyncRelayCommand LoadMatchCommand { get; }
    public AsyncRelayCommand ExportCommand { get; }
    public AsyncRelayCommand ExportAllCommand { get; }
    public RelayCommand PrintSummaryCommand { get; }
    public RelayCommand OpenFolderCommand { get; }

    // ---- Loading -------------------------------------------------------------------------------------------------------

    private void FilterChanged()
    {
        if (started && !holdRefresh) Reload(force: false);
    }

    /// <summary>Loads every tab (except the ERPNext match) for the filters, in the background, reading the period's bills again
    /// (new bills show). After the first load, changing a filter loads again by itself.</summary>
    public void Refresh() => Reload(force: true);

    /// <summary>Stops everything (the window closed): a load or ERPNext match still running is cancelled, the bills kept are
    /// dropped, and no filter change loads again.</summary>
    public void Close()
    {
        closed = true;
        loadCts?.Cancel();
        loadCts = null;
        matchCts?.Cancel();
        matchCts = null;
        range = null;
    }

    private void Reload(bool force)
    {
        if (closed) return;
        started = true;
        loadCts?.Cancel();
        loadCts = null;
        // The ERPNext match belongs to the filter it was read for: a new load drops it (and any match still being read).
        matchCts?.Cancel();
        matchCts = null;
        matchPeriod = null;
        MatchRows = [];
        if (From > To)
        {
            IsLoading = false;
            Message = "The From date is after the To date.";
            LoadTask = Task.CompletedTask;
            return;
        }
        var cts = new CancellationTokenSource();
        loadCts = cts;
        var f = Filter;
        // Same From and To: the bills already read are filtered, grouped and summed again in memory.
        var kept = !force && range is { } r && r.From == f.From && r.To == f.To ? r : null;
        LoadTask = LoadAsync(f, kept, cts.Token);
    }

    /// <summary>Runs <paramref name="work"/> on a background thread once every database read started before it has stopped, so
    /// two never run at once (a cancelled one stops at its next row).</summary>
    private async Task<T> OneAtATime<T>(Func<Task<T>> work, CancellationToken ct)
    {
        var previous = dbWork;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dbWork = done.Task;
        try
        {
            await previous.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return await Task.Run(work, ct).ConfigureAwait(false);
        }
        finally
        {
            done.SetResult();
        }
    }

    private async Task LoadAsync(ReportFilter f, RangeData? kept, CancellationToken ct)
    {
        IsLoading = true;
        Message = "";
        try
        {
            var hook = BeforeQuery;
            var (data, loaded) = await OneAtATime(async () =>
            {
                if (hook is not null) await hook(ct);
                ct.ThrowIfCancellationRequested();
                var d = kept ?? Read(f.From, f.To, ct);
                return (d, Compute(f, d, ct));
            }, ct);
            if (ct.IsCancellationRequested || closed) return;
            range = data;
            Apply(f, loaded);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // a newer load took over, or the window closed
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested) Message = $"Could not load the reports: {ex.Message}";
        }
        finally
        {
            if (!ct.IsCancellationRequested) IsLoading = false;
        }
    }

    /// <summary>What one period's reports are worked out from, read once per From/To: the bills (slimmed), the deliveries, shifts,
    /// approvals and shift events.</summary>
    private sealed record RangeData(DateOnly From, DateOnly To, IReadOnlyList<Receipt> Bills, IReadOnlyList<Delivery> Deliveries,
        IReadOnlyList<(ShiftOpening Opening, ShiftClosing? Closing)> Shifts, IReadOnlyList<ApprovalRecord> Approvals,
        IReadOnlyList<ShiftEvent> Events);

    private sealed record Loaded(IReadOnlyList<string> Cashiers, IReadOnlyList<string> Counters, ReportSummary Summary,
        IReadOnlyList<TypeRow> TypeRows, IReadOnlyList<PeriodRow> PeriodRows, IReadOnlyList<CashierRow> CashierRows,
        IReadOnlyList<ShiftLine> ShiftRows, IReadOnlyList<ItemRow> Items, IReadOnlyList<NamedTotal> Departments,
        IReadOnlyList<CreditCustomerRow> Credit, IReadOnlyList<ActivityRow> Activity);

    private static DateTimeOffset StartOf(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue), ShopOffset);

    private static string CashierOf(Receipt r) => string.IsNullOrWhiteSpace(r.CashierName) ? r.Cashier : r.CashierName!;

    /// <summary>The cash and card payment modes of every counter on this till.</summary>
    private (Func<string, bool> IsCash, Func<string, bool> IsCard) Modes()
    {
        var cash = ctx.Counters.Select(c => c.Modes.Cash).Where(m => !string.IsNullOrWhiteSpace(m)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var card = ctx.Counters.Select(c => c.Modes.Card).Where(m => !string.IsNullOrWhiteSpace(m)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return (cash.Contains, card.Contains);
    }

    /// <summary>The period's bills, slimmed, read row by row (cancellable on every row). Background thread only.</summary>
    private List<Receipt> ReadBills(DateOnly first, DateOnly last, CancellationToken ct)
    {
        Interlocked.Increment(ref rangeReads);
        var slim = new ReportBills();
        var bills = new List<Receipt>();
        ctx.Receipts.EachBetween(StartOf(first), StartOf(last.AddDays(1)), r => bills.Add(slim.Slim(r)), ct);
        return bills;
    }

    /// <summary>Runs on a background thread: the period's records, read-only.</summary>
    private RangeData Read(DateOnly first, DateOnly last, CancellationToken ct)
    {
        var since = StartOf(first);
        var until = StartOf(last.AddDays(1));
        var bills = ReadBills(first, last, ct);
        ct.ThrowIfCancellationRequested();
        var deliveries = ctx.Deliveries.CreatedBefore(until);
        ct.ThrowIfCancellationRequested();
        var shifts = ctx.Shifts.ShiftsOverlapping(since, until);
        var approvals = ctx.Approvals.Between(since, until);
        var events = ctx.Shifts.EventsBetween(since, until);
        ct.ThrowIfCancellationRequested();
        return new RangeData(first, last, bills, deliveries, shifts, approvals, events);
    }

    /// <summary>Runs on a background thread: the calculators, over the records of the period (no database read).</summary>
    private Loaded Compute(ReportFilter f, RangeData data, CancellationToken ct)
    {
        var (isCash, isCard) = Modes();
        var sale = ctx.NewSaleContextFor(ctx.DefaultCounter.PosProfile);
        var money = sale.Money;
        var departmentByItem = new Dictionary<string, string>(StringComparer.Ordinal);   // one catalog lookup per item for the load
        string DepartmentOf(string code) =>
            departmentByItem.TryGetValue(code, out var known) ? known : departmentByItem[code] = Departments.Of(sale.Catalog, code);

        var range = data.Bills;
        var cashierNames = range.Select(CashierOf).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var counterNames = range.Select(r => r.CounterName).OfType<string>().Where(c => c.Length > 0)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        ct.ThrowIfCancellationRequested();

        var bills = SalesReports.Apply(range, f, isCash, isCard);
        ct.ThrowIfCancellationRequested();
        var summary = SalesReports.Summarize(bills, money, isCash, isCard);
        var types = SalesReports.ByType(range, data.Deliveries, f, money, isCash, isCard);
        ct.ThrowIfCancellationRequested();
        var periods = SalesReports.ByPeriod(bills, money, isCash, isCard, f.Grouping);
        var byCashier = SalesReports.ByCashier(bills, money, isCash, isCard);
        ct.ThrowIfCancellationRequested();
        var items = SalesReports.ItemMovement(bills, DepartmentOf, money);
        ct.ThrowIfCancellationRequested();
        var departments = SalesReports.Departments(bills, DepartmentOf, money);
        var credit = CreditCustomerReport.Rows(bills, money);
        ct.ThrowIfCancellationRequested();

        // Shifts and Activity: the payment filter does not apply.
        // Shifts: those with a bill kept by the period, cashier and counter filters (a shift that ran past midnight shows on the
        // days it has bills; a cashier who billed in someone else's shift sees it).
        var anyPayment = SalesReports.Apply(range, f with { Payment = PaymentFilter.All }, isCash, isCard);
        var shiftIds = anyPayment.Select(r => r.ShiftClientId).ToHashSet(StringComparer.Ordinal);
        var withBills = data.Shifts.Where(s => shiftIds.Contains(s.Opening.ClientId)).ToList();
        var shiftRows = SalesReports.Shifts(withBills, isCash, isCard);
        var shifts = shiftRows.Select((row, i) => new ShiftLine(row, withBills[i].Closing is { } closing
                ? (string.IsNullOrWhiteSpace(closing.ClosedByName) ? closing.ClosedBy : closing.ClosedByName)
                : null))
            .ToList();
        var names = ctx.Authenticator.All().GroupBy(c => c.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Name, StringComparer.Ordinal);
        string Name(string id) => names.TryGetValue(id, out var n) && !string.IsNullOrWhiteSpace(n) ? n : id;
        var activity = SalesReports.Activity(data.Approvals, data.Events, anyPayment)
            .Select(a => a with { Cashier = Name(a.Cashier), ApprovedBy = a.ApprovedBy is { } by ? Name(by) : null })
            .Where(a => f.Cashier is null || a.Cashier == f.Cashier)
            .ToList();

        return new Loaded(cashierNames, counterNames, summary, types, periods, byCashier, shifts, items, departments, credit, activity);
    }

    /// <summary>Under a payment filter only that type's money is shown (a split bill's cash part under Cash, its card part under
    /// Card), so the cash total stays the cash kept in the drawer.</summary>
    private static PaymentSplit Only(PaymentSplit m, PaymentFilter p) => p switch
    {
        PaymentFilter.Cash => new PaymentSplit(m.CashKept, 0m, m.SplitCash, 0m, 0m),
        PaymentFilter.Card => new PaymentSplit(0m, m.Card, 0m, m.SplitCard, 0m),
        PaymentFilter.Credit => new PaymentSplit(0m, 0m, 0m, 0m, m.Credit),
        PaymentFilter.Split => m with { Credit = 0m },
        _ => m,
    };

    private void Apply(ReportFilter f, Loaded d)
    {
        var p = f.Payment;
        loadedFilter = f;
        Cashiers = d.Cashiers;
        Counters = d.Counters;
        Summary = d.Summary with { Money = Only(d.Summary.Money, p) };
        TypeRows = d.TypeRows.Select(r => r with { Money = Only(r.Money, p) }).ToList();
        TypeTotals = Totals(TypeRows, f);
        DeliveriesUnpaidCount = TypeTotals?.DeliveryUnpaidCount ?? 0;
        DeliveriesUnpaidWorth = TypeTotals?.DeliveryUnpaidWorth ?? 0m;
        PeriodRows = d.PeriodRows.Select(r => r with { Summary = r.Summary with { Money = Only(r.Summary.Money, p) } }).ToList();
        CashierRows = d.CashierRows.Select(r => r with { Money = Only(r.Money, p) }).ToList();
        ShiftRows = d.ShiftRows;
        allItems = d.Items;
        DepartmentNames = d.Items.Select(i => i.Department).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        FilterItems();
        DepartmentRows = d.Departments;
        CreditRows = d.Credit;
        ActivityRows = d.Activity;
    }

    /// <summary>The range's totals: every column summed, except deliveries unpaid, which are the last period's (end of range).</summary>
    private static TypeRow? Totals(IReadOnlyList<TypeRow> rows, ReportFilter f)
    {
        if (rows.Count == 0) return null;
        var last = rows[^1];
        return new TypeRow("Total", f.From,
            rows.Sum(r => r.CounterCount), rows.Sum(r => r.CounterAmount),
            rows.Sum(r => r.DeliveryMadeCount), rows.Sum(r => r.DeliveryMadeWorth),
            rows.Sum(r => r.DeliveryPaidCount), rows.Sum(r => r.DeliveryPaidAmount),
            last.DeliveryUnpaidCount, last.DeliveryUnpaidWorth,
            rows.Sum(r => r.DeliveryCancelledCount), rows.Sum(r => r.DeliveryCancelledWorth),
            rows.Sum(r => r.CreditCount), rows.Sum(r => r.CreditAmount), rows.Sum(r => r.CreditReturns),
            rows.Sum(r => r.ReturnsCount), rows.Sum(r => r.ReturnsAmount),
            new PaymentSplit(rows.Sum(r => r.Money.CashKept), rows.Sum(r => r.Money.Card), rows.Sum(r => r.Money.SplitCash),
                rows.Sum(r => r.Money.SplitCard), rows.Sum(r => r.Money.Credit)));
    }

    private void FilterItems()
    {
        var search = ItemSearch.Trim();
        ItemRows = allItems
            .Where(i => (Department is null || i.Department == Department)
                && (search.Length == 0 || i.ItemCode.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || i.ItemName.Contains(search, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    // ---- Presets -------------------------------------------------------------------------------------------------------

    private async Task ApplyPresetAsync(string? preset)
    {
        var today = SalesReports.DayOf(now());
        var monday = SalesReports.PeriodStart(today, ReportGrouping.Week);
        var firstOfMonth = new DateOnly(today.Year, today.Month, 1);
        (DateOnly From, DateOnly To)? range = preset switch
        {
            "Today" => (today, today),
            "Yesterday" => (today.AddDays(-1), today.AddDays(-1)),
            "This week" => (monday, today),
            "Last week" => (monday.AddDays(-7), monday.AddDays(-1)),
            "This month" => (firstOfMonth, today),
            "Last month" => (firstOfMonth.AddMonths(-1), firstOfMonth.AddDays(-1)),
            "Since the start" => (await FirstDayAsync(today), today),
            _ => null,
        };
        if (range is not { } r) return;
        holdRefresh = true;
        try
        {
            From = r.From;
            To = r.To;
        }
        finally
        {
            holdRefresh = false;
        }
        if (started) Refresh();
    }

    private async Task<DateOnly> FirstDayAsync(DateOnly today)
    {
        try
        {
            var first = await Task.Run(ctx.Receipts.FirstCreatedAt);
            return first is { } at && SalesReports.DayOf(at) < today ? SalesReports.DayOf(at) : today;
        }
        catch (Exception ex)
        {
            Message = $"Could not read the first bill: {ex.Message}";
            return today;
        }
    }

    // ---- ERPNext match -------------------------------------------------------------------------------------------------

    /// <summary>Reads what ERPNext holds for this till's bills over the period (read-only) and compares it day by day with the
    /// till's own bills (all of them: the cashier, counter and payment filters do not apply). Offline, it says so and the other
    /// tabs keep their figures.</summary>
    private async Task LoadMatchAsync()
    {
        if (closed) return;
        if (ctx.ErpMatch is not { } read)
        {
            Message = "ERPNext is not available on this till.";
            return;
        }
        if (From > To)
        {
            Message = "The From date is after the To date.";
            return;
        }
        if (ErpMatch.Days(From, To) > ErpMatch.MaxDays)
        {
            Message = MatchTooLong;
            return;
        }
        matchCts?.Cancel();
        var cts = new CancellationTokenSource();
        matchCts = cts;
        var ct = cts.Token;
        var (first, last) = (From, To);
        var till = $"TILL{ctx.TillNumber.ToString(CultureInfo.InvariantCulture)}";
        IsLoading = true;
        Message = "Reading ERPNext…";
        try
        {
            var load = LoadTask;
            var erp = await Task.Run(() => read(till, first, last, ct), ct);
            await load;                                    // a load still running finishes first (it never throws), so its bills can be used
            ct.ThrowIfCancellationRequested();
            // The till's side: the bills already read for the window when they cover the period, else read now (one database
            // read at a time, cancellable on every row).
            var rows = await OneAtATime(() =>
            {
                var kept = range is { } r && r.From <= first && r.To >= last ? r.Bills : null;
                var mine = kept?.Where(b => SalesReports.DayOf(b.CreatedAt) is var d && d >= first && d <= last).ToList()
                    ?? ReadBills(first, last, ct);
                return Task.FromResult(ErpMatch.Compare(mine, erp));
            }, ct);
            if (ct.IsCancellationRequested) return;      // the filter changed meanwhile: this result is for the old one
            MatchRows = rows;
            matchPeriod = (first, last);
            Message = "";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            MatchRows = [];
            matchPeriod = null;
            Message = $"Cannot reach ERPNext ({ex.Message}). The other reports are this till's own and still work.";
        }
        finally
        {
            if (!ct.IsCancellationRequested) IsLoading = false;
        }
    }

    // ---- Output --------------------------------------------------------------------------------------------------------

    private async Task ExportAsync(string report)
    {
        if (loadedFilter is not { } f)
        {
            Message = "Nothing to export yet.";
            return;
        }
        if (report == MatchReport && matchPeriod != (f.From, f.To))
        {
            Message = MatchFirst;
            return;
        }
        var names = report == AllReports
            ? ReportNames.Where(n => n != MatchReport || (MatchRows.Count > 0 && matchPeriod == (f.From, f.To))).ToList()
            : [report];
        var notes = new Dictionary<string, IReadOnlyList<string>>
        {
            // The item sheet is the list on screen, narrowed by the search and department: say so.
            [ItemReport] =
            [
                "Item search: " + (string.IsNullOrWhiteSpace(ItemSearch) ? "none" : ItemSearch.Trim()),
                "Department: " + (Department ?? "All"),
            ],
        };
        var export = new ReportExport($"TILL{ctx.TillNumber.ToString(CultureInfo.InvariantCulture)}", report, f, names.Select(Sheet).ToList())
        {
            Notes = notes,
        };
        try
        {
            var path = await Task.Run(() => exporter.Save(export, ReportExport.Folder));
            SavedPath = path;
            Message = $"Saved: {path}";
        }
        catch (Exception ex)
        {
            Message = $"Could not save the Excel file: {ex.Message}";
        }
    }

    public const string MatchFirst = "Check the ERPNext match for this period first (Check now), then export it.";

    private void PrintSummary()
    {
        if (loadedFilter is not { } f || Summary is not { } s)
        {
            Message = "Nothing to print yet.";
            return;
        }
        try
        {
            ctx.Output.PrintReportSummary("Sales summary", f, s, DeliveriesUnpaidCount, DeliveriesUnpaidWorth, supervisor.Name);
            Message = "The summary was printed.";
        }
        catch (Exception ex)
        {
            Message = $"The summary did not print: {ex.Message}";
        }
    }

    private void OpenFolder()
    {
        try
        {
            ctx.Dialogs.OpenFolder(ReportExport.Folder);
        }
        catch (Exception ex)
        {
            Message = $"Could not open the folder: {ex.Message}";
        }
    }

    private static string Time(DateTimeOffset at) => at.ToOffset(ShopOffset).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The match column of <see cref="MatchRow.LostChange"/>: any bill with change, not only split bills.</summary>
    public const string ChangeNotRecorded = "Bills whose change ERPNext did not record";

    private static object?[] MoneyCells(PaymentSplit m) => [m.CashKept, m.Card, m.SplitCash, m.SplitCard, m.Credit];

    private static readonly string[] MoneyHeader = ["Cash kept", "Card", "Split: cash part", "Split: card part", "Credit"];

    private static readonly string[] SummaryHeader =
        ["Bills", "Returns", "Gross (normal price)", "Offers", "Sales", "Returns amount", "Rounding", "Net sales", "VAT", "Net excl. VAT"];

    private static object?[] SummaryCells(ReportSummary s) =>
        [s.Bills, s.Returns, s.Gross, s.Offers, s.Sales, s.ReturnsAmount, s.Rounding, s.NetSales, s.Vat, s.NetExclVat, .. MoneyCells(s.Money)];

    private static IReadOnlyList<object?> TypeCells(TypeRow r) =>
    [
        r.Period, r.CounterCount, r.CounterAmount, r.DeliveryMadeCount, r.DeliveryMadeWorth, r.DeliveryPaidCount, r.DeliveryPaidAmount,
        r.DeliveryUnpaidCount, r.DeliveryUnpaidWorth, r.DeliveryCancelledCount, r.DeliveryCancelledWorth, r.CreditCount, r.CreditAmount,
        r.CreditReturns, r.ReturnsCount, r.ReturnsAmount, .. MoneyCells(r.Money),
    ];

    /// <summary>One report as a sheet: its header and rows, as on screen.</summary>
    private (string Sheet, IReadOnlyList<string> Header, IReadOnlyList<IReadOnlyList<object?>> Rows) Sheet(string report) => report switch
    {
        SummaryReport => (report, [.. SummaryHeader, .. MoneyHeader, "Deliveries unpaid", "Deliveries unpaid worth"],
            Summary is { } s ? [[.. SummaryCells(s), DeliveriesUnpaidCount, DeliveriesUnpaidWorth]] : []),
        TypeReport => (report,
            ["Period", "Counter sales", "Counter amount", "Deliveries made", "Made worth", "Deliveries paid", "Paid amount",
                "Unpaid at end", "Unpaid worth", "Deliveries cancelled", "Cancelled worth", "Credit sales", "Credit amount", "Credit returns",
                "Returns", "Returns amount", .. MoneyHeader],
            [.. TypeRows.Select(TypeCells), .. TypeTotals is { } t ? new[] { TypeCells(t) } : []]),
        PeriodReport => (report, ["Period", .. SummaryHeader, .. MoneyHeader],
            PeriodRows.Select(r => (IReadOnlyList<object?>)[r.Period, .. SummaryCells(r.Summary)]).ToList()),
        CashierReport => (report, ["Cashier", "Bills", "Net", .. MoneyHeader],
            CashierRows.Select(r => (IReadOnlyList<object?>)[r.Cashier, r.Bills, r.Net, .. MoneyCells(r.Money)]).ToList()),
        ShiftsReport => (report,
            ["Shift", "Counter", "Opened by", "Opened", "Closed by", "Closed", "Cash expected", "Cash counted", "Cash difference", "Card expected",
                "Card counted", "Card difference"],
            ShiftRows.Select(l => (l.Row, l.ClosedBy)).Select(x => (IReadOnlyList<object?>)[x.Row.Shift, x.Row.Counter, x.Row.OpenedBy,
                Time(x.Row.OpenedAt), x.ClosedBy, x.Row.ClosedAt is { } c ? Time(c) : "open", x.Row.CashExpected,
                x.Row.CashCounted, x.Row.CashDifference, x.Row.CardExpected, x.Row.CardCounted, x.Row.CardDifference]).ToList()),
        ItemReport => (report, ["Item code", "Item", "Department", "UOM", "Sold", "Returned", "Net quantity", "Amount"],
            ItemRows.Select(r => (IReadOnlyList<object?>)[r.ItemCode, r.ItemName, r.Department, r.Uom, r.Sold, r.Returned, r.Net, r.Amount]).ToList()),
        DepartmentReport => (report, ["Department", "Bills", "Amount"],
            DepartmentRows.Select(r => (IReadOnlyList<object?>)[r.Name, r.Count, r.Amount]).ToList()),
        CreditReport => (report, ["Customer", "Credit sales", "Sales amount", "Credit returns", "Net on account"],
            CreditRows.Select(r => (IReadOnlyList<object?>)[r.Name, r.SalesCount, r.Sales, r.Returns, r.Net]).ToList()),
        ActivityReport => (report, ["When", "What", "Cashier", "Approved by", "Bill", "Item", "Amount", "Reason"],
            ActivityRows.Select(r => (IReadOnlyList<object?>)[Time(r.At), r.What, r.Cashier, r.ApprovedBy, r.Bill, r.Item, r.Amount, r.Reason]).ToList()),
        MatchReport => (report,
            ["Day", "Till bills", "Till total", "ERPNext bills", "ERPNext total", "Difference", "Till rounding", "Not in ERPNext",
                "Not consolidated", ChangeNotRecorded, "Only in ERPNext", "Cancelled in ERPNext"],
            MatchRows.Select(r => (IReadOnlyList<object?>)[Day(r.Day), r.TillBills, r.TillTotal, r.ErpBills, r.ErpTotal, r.Difference,
                r.TillRounding, r.NotInErp, r.NotConsolidated, r.LostChange, r.ErpOnly, r.CancelledInErp]).ToList()),
        _ => throw new ArgumentException($"Unknown report: {report}", nameof(report)),
    };

    /// <summary>Used when the till has no Excel writer: every export says so.</summary>
    private sealed class NoExporter : IReportExporter
    {
        public static readonly NoExporter Instance = new();
        public string Save(ReportExport export, string folder) => throw new InvalidOperationException("Excel export is not available on this till yet.");
    }
}
