using TillPOS.Core.Reports;
using TillPOS.Core.Sales;
using TillPOS.Core.Security;
using TillPOS.Core.Shifts;
using TillPOS.Presentation;

namespace TillPOS.Tests.Presentation;

/// <summary>The Reports window's view model: supervisor only, read-only, loaded in the background from this till's own bills.</summary>
public sealed class ReportsViewModelTests : IDisposable
{
    private static readonly TimeSpan Uae = TimeSpan.FromHours(4);
    private const string Cash = "Cash Counter 2";
    private const string Card = "Credit Card";
    private readonly PresentationFixture f = new();
    private readonly FakeExporter exporter = new();

    public void Dispose() => f.Dispose();

    private static DateTimeOffset At(int month, int day, int hour = 10) => new(2026, month, day, hour, 0, 0, Uae);

    private static Receipt Bill(string id, decimal grand, ReceiptPayment[] payments, DateTimeOffset at, decimal change = 0m,
        bool credit = false, string cashier = "simran", string cashierName = "Simran", ReceiptKind kind = ReceiptKind.Sale,
        string? customer = null, string item = "MILK", string? approvedBy = null, string shift = "S1") =>
        new(id, kind, null, shift, cashier, at,
            [new ReceiptLine(1, item, item, null, "PCS", 1m, kind == ReceiptKind.Return ? -1m : 1m, Math.Abs(grand), Math.Abs(grand), grand, null, null, false, null)],
            grand, grand, 0m, grand, false, 0m, 0m, payments, change, 0m, approvedBy)
        {
            IsCredit = credit,
            CashierName = cashierName,
            CounterName = "Counter 2",
            Customer = customer,
            CustomerName = customer,
        };

    private ReportsViewModel NewVm(TillContext? ctx = null) => new(ctx ?? f.Ctx, PresentationFixture.Sup, () => f.Clock.Now, exporter);

    private static async Task Load(ReportsViewModel vm)
    {
        vm.RefreshCommand.Execute(null);
        await vm.LoadTask;
    }

    private static List<ApprovalRecord> Approvals(TillContext ctx) =>
        ctx.Approvals.Between(DateTimeOffset.MinValue.AddYears(1), DateTimeOffset.MaxValue.AddYears(-1)).ToList();

    [Fact]
    public async Task Opening_needs_a_supervisor_pin_and_is_logged()
    {
        f.Dialogs.Pins.Enqueue("1111");                       // a cashier's PIN
        await ReportsViewModel.OpenAsync(f.Ctx, f.Session);
        Assert.Empty(f.Dialogs.Reports);
        Assert.DoesNotContain(Approvals(f.Ctx), a => a.Action == ApprovalAction.ReportsOpened);

        f.Dialogs.Pins.Enqueue("9999");
        await ReportsViewModel.OpenAsync(f.Ctx, f.Session);
        var vm = Assert.Single(f.Dialogs.Reports);
        var opened = Assert.Single(Approvals(f.Ctx), a => a.Action == ApprovalAction.ReportsOpened);
        Assert.Equal("sup", opened.SupervisorId);
        await vm.LoadTask;
        Assert.Equal("", vm.Message);
    }

    [Fact]
    public async Task Once_there_is_a_reports_pin_a_supervisor_pin_no_longer_opens_reports()
    {
        f.ExtraCashiers.Add(PresentationFixture.ReportsEntry);
        f.Dialogs.Pins.Enqueue("9999");
        await ReportsViewModel.OpenAsync(f.Ctx, f.Session);
        Assert.Empty(f.Dialogs.Reports);
        Assert.Equal("That is not the Reports PIN.", Assert.Single(f.Dialogs.Infos));
        Assert.DoesNotContain(Approvals(f.Ctx), a => a.Action == ApprovalAction.ReportsOpened);

        f.Dialogs.Pins.Enqueue("7777");
        await ReportsViewModel.OpenAsync(f.Ctx, f.Session);
        await Assert.Single(f.Dialogs.Reports).LoadTask;
        Assert.Equal("reports", Assert.Single(Approvals(f.Ctx), a => a.Action == ApprovalAction.ReportsOpened).SupervisorId);
    }

    [Fact]
    public async Task The_reports_pin_approves_nothing_else_and_does_not_log_in()
    {
        f.ExtraCashiers.Add(PresentationFixture.ReportsEntry);
        f.Dialogs.Pins.Enqueue("7777");
        Assert.Null(await new SupervisorGate(f.Ctx, f.Session).ApproveAsync(ApprovalAction.BillVoid, "Void bill"));

        var session = new SessionState();
        var login = new LoginViewModel(f.Ctx, session, () => "sale");
        foreach (var d in "7777") login.DigitCommand.Execute(d.ToString());
        login.LoginCommand.Execute(null);
        Assert.Null(session.Cashier);
        Assert.Equal("This PIN only opens Reports.", login.Message);
    }

    [Fact]
    public async Task Opening_with_no_pin_does_nothing()
    {
        await ReportsViewModel.OpenAsync(f.Ctx, f.Session);
        Assert.Empty(f.Dialogs.Reports);
        Assert.Empty(Approvals(f.Ctx));
    }

    [Fact]
    public async Task Loads_in_the_background_and_a_new_filter_cancels_the_old_load()
    {
        f.Ctx.Receipts.Save(Bill("B1", 10m, [new ReceiptPayment(Cash, 10m)], At(10, 7, 9)));
        f.Ctx.Receipts.Save(Bill("B2", 5m, [new ReceiptPayment(Card, 5m)], At(10, 7, 9), cashier: "ali", cashierName: "Ali"));
        var vm = NewVm();
        var release = new TaskCompletionSource();
        var entered = new TaskCompletionSource();
        var calls = 0;
        var firstToken = CancellationToken.None;
        vm.BeforeQuery = async ct =>
        {
            if (Interlocked.Increment(ref calls) != 1) return;
            firstToken = ct;
            entered.SetResult();
            await release.Task.WaitAsync(ct);                          // the first load hangs until it is cancelled
        };

        vm.RefreshCommand.Execute(null);
        var first = vm.LoadTask;
        await entered.Task;                                            // the first load is running in the background
        Assert.True(vm.IsLoading);
        Assert.False(first.IsCompleted);                               // the caller was not kept waiting

        vm.Cashier = "Ali";                                            // a new filter starts a new load
        var second = vm.LoadTask;
        Assert.NotSame(first, second);
        await second;
        await first;

        Assert.True(firstToken.IsCancellationRequested);
        Assert.Equal(2, calls);
        Assert.False(vm.IsLoading);
        Assert.Equal(1, vm.Summary!.Bills);
        Assert.Equal(5m, vm.Summary.NetSales);
        Assert.Equal(["Ali", "Simran"], vm.Cashiers);                  // from the bills, whatever the cashier filter
    }

    [Fact]
    public void This_month_preset_sets_first_to_today()
    {
        var vm = NewVm();
        vm.ApplyPresetCommand.Execute("This month");
        Assert.Equal(new DateOnly(2026, 10, 1), vm.From);
        Assert.Equal(new DateOnly(2026, 10, 7), vm.To);

        vm.ApplyPresetCommand.Execute("Last month");
        Assert.Equal((new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30)), (vm.From, vm.To));
        vm.ApplyPresetCommand.Execute("This week");                      // 7 Oct 2026 is a Wednesday
        Assert.Equal((new DateOnly(2026, 10, 5), new DateOnly(2026, 10, 7)), (vm.From, vm.To));
        vm.ApplyPresetCommand.Execute("Last week");
        Assert.Equal((new DateOnly(2026, 9, 28), new DateOnly(2026, 10, 4)), (vm.From, vm.To));
        vm.ApplyPresetCommand.Execute("Yesterday");
        Assert.Equal((new DateOnly(2026, 10, 6), new DateOnly(2026, 10, 6)), (vm.From, vm.To));
        vm.ApplyPresetCommand.Execute("Today");
        Assert.Equal((new DateOnly(2026, 10, 7), new DateOnly(2026, 10, 7)), (vm.From, vm.To));
        Assert.Equal(["Today", "Yesterday", "This week", "Last week", "This month", "Last month", "Since the start"], vm.Presets);
    }

    [Fact]
    public async Task Since_the_start_begins_on_the_first_bills_day()
    {
        f.Ctx.Receipts.Save(Bill("OLD", 1m, [new ReceiptPayment(Cash, 1m)], At(3, 2)));
        f.Ctx.Receipts.Save(Bill("NEW", 1m, [new ReceiptPayment(Cash, 1m)], At(10, 1)));
        var vm = NewVm();
        await vm.ApplyPresetCommand.ExecuteAsync("Since the start");
        Assert.Equal((new DateOnly(2026, 3, 2), new DateOnly(2026, 10, 7)), (vm.From, vm.To));
    }

    [Fact]
    public async Task Totals_come_from_this_tills_bills_only()
    {
        var erpCalls = 0;
        var ctx = f.Ctx with { ErpMatch = (_, _, _, _) => { erpCalls++; return Task.FromResult<IReadOnlyList<ErpBill>>([]); } };
        ctx.Receipts.Save(Bill("B1", 10m, [new ReceiptPayment(Cash, 20m)], At(10, 7, 9), change: 10m));
        ctx.Receipts.Save(Bill("B2", 5m, [new ReceiptPayment(Card, 5m)], At(10, 7, 11)));
        ctx.Receipts.Save(Bill("R1", -2m, [new ReceiptPayment(Cash, -2m)], At(10, 7, 12), kind: ReceiptKind.Return, approvedBy: "sup"));
        ctx.Receipts.Save(Bill("YESTERDAY", 99m, [new ReceiptPayment(Cash, 99m)], At(10, 6)));
        var vm = NewVm(ctx);

        await Load(vm);

        Assert.Equal(0, erpCalls);
        var s = vm.Summary!;
        Assert.Equal((2, 1, 15m, -2m, 13m), (s.Bills, s.Returns, s.Sales, s.ReturnsAmount, s.NetSales));
        Assert.Equal(new PaymentSplit(8m, 5m, 0m, 0m, 0m), s.Money);   // cash kept after change, less the refund
        Assert.Equal(["Counter 2"], vm.Counters);
        Assert.Single(vm.PeriodRows);
        Assert.Equal(13m, Assert.Single(vm.CashierRows).Net);
        var milk = Assert.Single(vm.ItemRows);
        Assert.Equal((2m, 1m, 1m, 13m), (milk.Sold, milk.Returned, milk.Net, milk.Amount));
        Assert.Equal("Dairy", milk.Department);
        Assert.Equal("Dairy", Assert.Single(vm.DepartmentRows).Name);
        Assert.Empty(vm.MatchRows);
    }

    [Fact]
    public async Task Payment_filter_shows_only_that_types_money()
    {
        f.Ctx.Receipts.Save(Bill("CASH", 10m, [new ReceiptPayment(Cash, 20m)], At(10, 7, 9), change: 10m));
        f.Ctx.Receipts.Save(Bill("CARD", 5m, [new ReceiptPayment(Card, 5m)], At(10, 7, 9)));
        f.Ctx.Receipts.Save(Bill("SPLIT", 7m, [new ReceiptPayment(Card, 4m), new ReceiptPayment(Cash, 3m)], At(10, 7, 9)));
        f.Ctx.Receipts.Save(Bill("CREDIT", 8m, [], At(10, 7, 9), credit: true, customer: "Hotel"));
        var vm = NewVm();
        await Load(vm);
        Assert.Equal(new PaymentSplit(13m, 9m, 3m, 4m, 8m), vm.Summary!.Money);

        vm.Payment = PaymentFilter.Cash;
        await vm.LoadTask;
        Assert.Equal(2, vm.Summary!.Bills);                              // the cash bill and the split bill
        Assert.Equal(new PaymentSplit(13m, 0m, 3m, 0m, 0m), vm.Summary.Money);
        Assert.Equal(new PaymentSplit(13m, 0m, 3m, 0m, 0m), Assert.Single(vm.CashierRows).Money);
        Assert.Equal(new PaymentSplit(13m, 0m, 3m, 0m, 0m), vm.TypeTotals!.Money);

        vm.Payment = PaymentFilter.Card;
        await vm.LoadTask;
        Assert.Equal(new PaymentSplit(0m, 9m, 0m, 4m, 0m), vm.Summary!.Money);

        vm.Payment = PaymentFilter.Credit;
        await vm.LoadTask;
        Assert.Equal(new PaymentSplit(0m, 0m, 0m, 0m, 8m), vm.Summary!.Money);
        Assert.Equal(new CreditCustomerRow("Hotel", 1, 8m, 0m, 8m), Assert.Single(vm.CreditRows));
    }

    [Fact]
    public async Task Type_totals_take_unpaid_from_the_last_row_and_deliveries_ignore_the_payment_filter()
    {
        Delivery Order(string id, DateTimeOffset at, decimal worth) => new(id, DeliveryStatus.Open, at, "S1", "simran", "Simran", "Counter 2",
            Bill(id, worth, [], at), worth, 0m);
        f.Ctx.Deliveries.Add(Order("D1", At(10, 2), 20m));             // still out
        f.Ctx.Deliveries.Add(Order("D2", At(10, 3), 30m));
        f.Ctx.Deliveries.Cancel("D2", At(10, 5), "sup", "Refused");
        var vm = NewVm();
        vm.From = new DateOnly(2026, 10, 1);
        vm.To = new DateOnly(2026, 10, 7);
        vm.Grouping = ReportGrouping.Day;

        await Load(vm);

        Assert.Equal(7, vm.TypeRows.Count);
        var total = vm.TypeTotals!;
        Assert.Equal("Total", total.Period);
        Assert.Equal((2, 50m), (total.DeliveryMadeCount, total.DeliveryMadeWorth));
        Assert.Equal((1, 30m), (total.DeliveryCancelledCount, total.DeliveryCancelledWorth));
        Assert.Equal((1, 20m), (total.DeliveryUnpaidCount, total.DeliveryUnpaidWorth));   // the end-of-range figure, not a sum
        Assert.Equal((1, 20m), (vm.DeliveriesUnpaidCount, vm.DeliveriesUnpaidWorth));
        Assert.Equal("Deliveries ignore the payment filter.", vm.DeliveriesNote);

        vm.Payment = PaymentFilter.Card;
        await vm.LoadTask;
        Assert.Equal(2, vm.TypeTotals!.DeliveryMadeCount);
        Assert.Equal(1, vm.DeliveriesUnpaidCount);
    }

    [Fact]
    public async Task Activity_shows_names_for_ids()
    {
        f.Ctx.Approvals.Add(new ApprovalRecord("A1", ApprovalAction.LineVoid, "simran", "sup", "S1", null, "MILK", 6.79m, "Wrong item", At(10, 7, 9)));
        f.Ctx.Approvals.Add(new ApprovalRecord("A2", ApprovalAction.BillVoid, "ghost", "sup", "S1", null, null, 1m, null, At(10, 7, 9)));
        var vm = NewVm();

        await Load(vm);

        var line = Assert.Single(vm.ActivityRows, a => a.What == "LineVoid");
        Assert.Equal(("Simran", "Supervisor"), (line.Cashier, line.ApprovedBy));
        Assert.Equal("ghost", Assert.Single(vm.ActivityRows, a => a.What == "BillVoid").Cashier);   // unknown ids stay as ids
    }

    [Fact]
    public async Task From_after_to_is_refused_without_loading()
    {
        var vm = NewVm();
        var queries = 0;
        vm.BeforeQuery = _ => { queries++; return Task.CompletedTask; };
        vm.From = new DateOnly(2026, 10, 8);
        vm.To = new DateOnly(2026, 10, 7);

        await Load(vm);

        Assert.Equal(0, queries);
        Assert.Equal("The From date is after the To date.", vm.Message);
        Assert.Null(vm.Summary);
    }

    [Fact]
    public async Task Match_offline_says_cannot_reach_erpnext_and_keeps_the_other_tabs()
    {
        var ctx = f.Ctx with { ErpMatch = (_, _, _, _) => Task.FromException<IReadOnlyList<ErpBill>>(new HttpRequestException("No route")) };
        ctx.Receipts.Save(Bill("B1", 10m, [new ReceiptPayment(Cash, 10m)], At(10, 7, 9)));
        var vm = NewVm(ctx);
        await Load(vm);

        await vm.LoadMatchCommand.ExecuteAsync(null);

        Assert.StartsWith("Cannot reach ERPNext", vm.Message);
        Assert.Empty(vm.MatchRows);
        Assert.Equal(10m, vm.Summary!.NetSales);
        Assert.Single(vm.ItemRows);
    }

    [Fact]
    public async Task Match_compares_this_tills_bills_with_erpnext()
    {
        (string Till, DateOnly From, DateOnly To)? asked = null;
        var ctx = f.Ctx with
        {
            ErpMatch = (till, from, to, _) =>
            {
                asked = (till, from, to);
                return Task.FromResult<IReadOnlyList<ErpBill>>([new ErpBill("B1", "POS Invoice", new DateOnly(2026, 10, 7), 1, 10m, "Consolidated", false, 0m)]);
            },
        };
        ctx.Receipts.Save(Bill("B1", 10m, [new ReceiptPayment(Cash, 10m)], At(10, 7, 9)));
        ctx.Receipts.Save(Bill("B2", 4m, [new ReceiptPayment(Cash, 4m)], At(10, 7, 9)));
        var vm = NewVm(ctx);
        await Load(vm);

        await vm.LoadMatchCommand.ExecuteAsync(null);

        Assert.Equal(("TILL2", new DateOnly(2026, 10, 7), new DateOnly(2026, 10, 7)), asked);
        var day = Assert.Single(vm.MatchRows);
        Assert.Equal((2, 14m, 1, 10m, 1), (day.TillBills, day.TillTotal, day.ErpBills, day.ErpTotal, day.NotInErp));
    }

    [Fact]
    public async Task Match_without_erpnext_says_it_is_not_available()
    {
        var vm = NewVm();
        await Load(vm);
        await vm.LoadMatchCommand.ExecuteAsync(null);
        Assert.Equal("ERPNext is not available on this till.", vm.Message);
    }

    [Fact]
    public async Task Export_writes_to_the_fixed_folder_with_the_agreed_file_name()
    {
        f.Ctx.Receipts.Save(Bill("B1", 10m, [new ReceiptPayment(Cash, 10m)], At(11, 3)));
        var vm = NewVm();
        vm.From = new DateOnly(2026, 11, 1);
        vm.To = new DateOnly(2026, 11, 30);
        await Load(vm);
        vm.SelectedReport = "Sales by type";

        await vm.ExportCommand.ExecuteAsync(null);

        var (export, folder) = Assert.Single(exporter.Saved);
        Assert.Equal(@"C:\TillPOS Reports\", folder);
        Assert.Equal("TILL2 Sales by type 2026-11-01 to 2026-11-30.xlsx", export.FileName);
        Assert.Equal("Sales by type", Assert.Single(export.Sheets).Sheet);
        Assert.Equal(@"C:\TillPOS Reports\TILL2 Sales by type 2026-11-01 to 2026-11-30.xlsx", vm.SavedPath);
        Assert.Contains(vm.SavedPath!, vm.Message);

        await vm.ExportAllCommand.ExecuteAsync(null);
        var all = exporter.Saved[1].Export;
        Assert.Equal("TILL2 All reports 2026-11-01 to 2026-11-30.xlsx", all.FileName);
        Assert.Equal(["Summary", "Sales by type", "By period", "By cashier", "Shifts", "Item movement", "Departments", "Credit customers", "Activity"],
            all.Sheets.Select(s => s.Sheet));

        vm.OpenFolderCommand.Execute(null);
        Assert.Equal([@"C:\TillPOS Reports\"], f.Dialogs.OpenedFolders);
    }

    [Fact]
    public async Task A_failed_export_says_so()
    {
        exporter.Fail = true;
        var vm = NewVm();
        await Load(vm);
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.StartsWith("Could not save the Excel file", vm.Message);
        Assert.Null(vm.SavedPath);
    }

    [Fact]
    public async Task Print_summary_goes_to_the_receipt_printer_with_the_supervisor()
    {
        f.Ctx.Receipts.Save(Bill("B1", 10m, [new ReceiptPayment(Cash, 10m)], At(10, 7, 9)));
        var vm = NewVm();
        await Load(vm);

        vm.PrintSummaryCommand.Execute(null);

        var printed = Assert.Single(f.Output.ReportSummaries);
        Assert.Equal(("Supervisor", 10m, new DateOnly(2026, 10, 7)), (printed.PrintedBy, printed.Summary.NetSales, printed.Filter.From));
        Assert.Empty(f.Output.Printed);                                  // no receipt, no drawer
    }

    [Fact]
    public async Task Item_search_and_department_filter_the_item_rows()
    {
        f.Ctx.Receipts.Save(Bill("B1", 10m, [new ReceiptPayment(Cash, 10m)], At(10, 7, 9)));
        f.Ctx.Receipts.Save(Bill("B2", 3m, [new ReceiptPayment(Cash, 3m)], At(10, 7, 9), item: "000089"));
        var vm = NewVm();
        await Load(vm);
        Assert.Equal(2, vm.ItemRows.Count);
        Assert.Equal(["Dairy", "Food"], vm.DepartmentNames);

        vm.ItemSearch = "0000";
        Assert.Equal("000089", Assert.Single(vm.ItemRows).ItemCode);
        vm.ItemSearch = "";
        vm.Department = "Dairy";
        Assert.Equal("MILK", Assert.Single(vm.ItemRows).ItemCode);
    }

    [Fact]
    public async Task Opening_reports_does_not_touch_the_sale()
    {
        f.LogInWithOpenShift();
        var sale = new SaleViewModel(f.Ctx, f.Session, new SupervisorGate(f.Ctx, f.Session), (_, _) => "pay", () => "login");
        sale.Scan("111");
        var autosave = f.Ctx.Kv.GetValue(SaleViewModel.AutosaveKey);
        var lines = sale.Cart.Lines.ToList();
        Assert.NotNull(autosave);

        f.Dialogs.Pins.Enqueue("9999");
        await sale.ReportsCommand.ExecuteAsync(null);
        await Assert.Single(f.Dialogs.Reports).LoadTask;

        Assert.Equal(lines, sale.Cart.Lines);
        Assert.Equal(autosave, f.Ctx.Kv.GetValue(SaleViewModel.AutosaveKey));
        Assert.Same(f.Session.Cashier, PresentationFixture.Simran);
        Assert.Empty(f.Ctx.Receipts.ListPending(10));
        var opened = Assert.Single(Approvals(f.Ctx), a => a.Action == ApprovalAction.ReportsOpened);
        Assert.Equal(("simran", f.Session.Shift!.ClientId), (opened.CashierId, opened.ShiftClientId));
    }

    [Fact]
    public async Task The_login_screen_opens_reports_with_a_supervisor_pin()
    {
        var login = new LoginViewModel(f.Ctx, f.Session, () => "sale");
        f.Dialogs.Pins.Enqueue("9999");
        await login.ReportsCommand.ExecuteAsync(null);
        Assert.Single(f.Dialogs.Reports);
        var opened = Assert.Single(Approvals(f.Ctx), a => a.Action == ApprovalAction.ReportsOpened);
        Assert.Equal(("", ""), (opened.CashierId, opened.ShiftClientId));
    }

    private void Shift(string id, string openedBy, string openedByName, DateTimeOffset opened, DateTimeOffset? closed = null)
    {
        f.Ctx.Shifts.Open(new ShiftOpening(id, openedBy, PresentationFixture.CounterTwo.PosProfile, opened, [new ReceiptPayment(Cash, 100m)])
        {
            CounterName = "Counter 2",
            CashierName = openedByName,
        });
        if (closed is { } at)
            f.Ctx.Shifts.Close(new ShiftClosing(id, at, [new ShiftModeSummary(Cash, 100m, 110m, 110m, 0m)], 1, 0, 10m, 10m, 0m)
            {
                ClosedBy = "sup",
                ClosedByName = "Supervisor",
            });
    }

    /// <summary>A night shift 23:00–01:00 billed before midnight; a day shift opened by Simran in which Ali also billed; an empty
    /// shift still open.</summary>
    private void ThreeShifts()
    {
        Shift("S-NIGHT", "simran", "Simran", At(10, 5, 23), At(10, 6, 1));
        f.Ctx.Receipts.Save(Bill("N1", 10m, [new ReceiptPayment(Cash, 10m)], At(10, 5, 23).AddMinutes(30), shift: "S-NIGHT"));
        Shift("S-DAY", "simran", "Simran", At(10, 6, 8), At(10, 6, 16));
        f.Ctx.Receipts.Save(Bill("D1", 5m, [new ReceiptPayment(Cash, 5m)], At(10, 6, 9), shift: "S-DAY"));
        f.Ctx.Receipts.Save(Bill("D2", 7m, [new ReceiptPayment(Cash, 7m)], At(10, 6, 10), cashier: "ali", cashierName: "Ali", shift: "S-DAY"));
        Shift("S-EMPTY", "simran", "Simran", At(10, 6, 18));
    }

    [Fact]
    public async Task Shifts_are_those_with_a_bill_in_the_period_and_show_who_closed_them()
    {
        ThreeShifts();
        var vm = NewVm();
        vm.From = vm.To = new DateOnly(2026, 10, 6);
        await Load(vm);
        var day = Assert.Single(vm.ShiftRows);                          // not the night shift (its bills are on the 5th), not the empty one
        Assert.Equal(("S-DAY", "Simran", "Supervisor"), (day.Row.Shift, day.Row.OpenedBy, day.ClosedBy));

        vm.From = vm.To = new DateOnly(2026, 10, 5);
        await vm.LoadTask;
        Assert.Equal("S-NIGHT", Assert.Single(vm.ShiftRows).Row.Shift);  // it crossed midnight, but only has bills on the 5th

        vm.To = new DateOnly(2026, 10, 6);
        await vm.LoadTask;
        Assert.Equal(["S-NIGHT", "S-DAY"], vm.ShiftRows.Select(s => s.Row.Shift));
        vm.SelectedReport = "Shifts";
        await vm.ExportCommand.ExecuteAsync(null);
        var sheet = Assert.Single(exporter.Saved[0].Export.Sheets);
        Assert.Equal("Supervisor", sheet.Rows[0][sheet.Header.ToList().IndexOf("Closed by")]);
    }

    [Fact]
    public async Task A_cashier_who_billed_in_another_cashiers_shift_sees_that_shift()
    {
        ThreeShifts();
        var vm = NewVm();
        vm.From = vm.To = new DateOnly(2026, 10, 6);
        vm.Cashier = "Ali";
        await Load(vm);
        Assert.Equal("S-DAY", Assert.Single(vm.ShiftRows).Row.Shift);    // opened by Simran
        Assert.Null(new[] { "S-EMPTY" }.FirstOrDefault(id => vm.ShiftRows.Any(s => s.Row.Shift == id)));
    }

    [Fact]
    public async Task The_match_belongs_to_its_period()
    {
        var answers = new Queue<TaskCompletionSource<IReadOnlyList<ErpBill>>>();
        var ctx = f.Ctx with { ErpMatch = (_, _, _, _) => answers.Dequeue().Task };
        ctx.Receipts.Save(Bill("B1", 10m, [new ReceiptPayment(Cash, 10m)], At(10, 7, 9)));
        var vm = NewVm(ctx);
        await Load(vm);

        var ready = new TaskCompletionSource<IReadOnlyList<ErpBill>>();
        ready.SetResult([new ErpBill("B1", "POS Invoice", new DateOnly(2026, 10, 7), 1, 10m, "Consolidated", false, 0m)]);
        answers.Enqueue(ready);
        await vm.LoadMatchCommand.ExecuteAsync(null);
        Assert.Single(vm.MatchRows);
        await vm.ExportAllCommand.ExecuteAsync(null);
        Assert.Contains("ERPNext match", exporter.Saved[^1].Export.Sheets.Select(s => s.Sheet));

        vm.From = new DateOnly(2026, 10, 1);                              // a new period: the old match is dropped
        await vm.LoadTask;
        Assert.Empty(vm.MatchRows);
        await vm.ExportAllCommand.ExecuteAsync(null);
        Assert.DoesNotContain("ERPNext match", exporter.Saved[^1].Export.Sheets.Select(s => s.Sheet));

        var late = new TaskCompletionSource<IReadOnlyList<ErpBill>>();
        answers.Enqueue(late);
        var reading = vm.LoadMatchCommand.ExecuteAsync(null);
        vm.To = new DateOnly(2026, 10, 6);                                // changed while ERPNext was being read
        late.SetResult([new ErpBill("B1", "POS Invoice", new DateOnly(2026, 10, 7), 1, 10m, "Consolidated", false, 0m)]);
        await reading;
        await vm.LoadTask;
        Assert.Empty(vm.MatchRows);                                       // the late answer for the old period is discarded
        Assert.DoesNotContain("Cannot reach", vm.Message);
    }

    [Fact]
    public async Task Same_period_filters_are_worked_out_again_without_reading_the_database()
    {
        f.Ctx.Receipts.Save(Bill("CASH", 10m, [new ReceiptPayment(Cash, 10m)], At(10, 7, 9)));
        f.Ctx.Receipts.Save(Bill("CARD", 5m, [new ReceiptPayment(Card, 5m)], At(10, 7, 9), cashier: "ali", cashierName: "Ali"));
        var vm = NewVm();
        await Load(vm);
        Assert.Equal(1, vm.RangeReads);

        vm.Payment = PaymentFilter.Card;
        await vm.LoadTask;
        Assert.Equal((1, 5m), (vm.Summary!.Bills, vm.Summary.NetSales));
        vm.Payment = PaymentFilter.All;
        vm.Grouping = ReportGrouping.Month;
        vm.Cashier = "Simran";
        vm.Counter = "Counter 2";
        await vm.LoadTask;
        Assert.Equal((1, 10m), (vm.Summary!.Bills, vm.Summary.NetSales));
        Assert.Equal(["Ali", "Simran"], vm.Cashiers);
        Assert.Equal("2026-10", Assert.Single(vm.PeriodRows).Period);
        Assert.Equal(1, vm.RangeReads);                                  // all from the bills already read

        f.Ctx.Receipts.Save(Bill("NEW", 3m, [new ReceiptPayment(Cash, 3m)], At(10, 7, 11)));
        await Load(vm);                                                   // Refresh reads again: the new bill shows
        Assert.Equal(2, vm.RangeReads);
        Assert.Equal(13m, vm.Summary!.NetSales);

        vm.From = new DateOnly(2026, 10, 6);                              // a new period reads again
        await vm.LoadTask;
        Assert.Equal(3, vm.RangeReads);
    }

    [Fact]
    public async Task Only_one_load_runs_at_a_time()
    {
        f.Ctx.Receipts.Save(Bill("B1", 10m, [new ReceiptPayment(Cash, 10m)], At(10, 7, 9)));
        var vm = NewVm();
        var release = new TaskCompletionSource();
        var entered = new TaskCompletionSource();
        var running = 0;
        var most = 0;
        var calls = 0;
        CancellationToken firstToken = default;
        vm.BeforeQuery = async ct =>
        {
            var now = Interlocked.Increment(ref running);
            most = Math.Max(most, now);
            try
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    firstToken = ct;
                    entered.SetResult();
                    await release.Task;                                    // ignores the cancel: a read that is slow to stop
                }
            }
            finally
            {
                Interlocked.Decrement(ref running);
            }
        };

        vm.RefreshCommand.Execute(null);
        var first = vm.LoadTask;
        await entered.Task;
        vm.From = new DateOnly(2026, 10, 1);                              // supersedes the first load
        var second = vm.LoadTask;
        await Task.Delay(100);
        Assert.True(firstToken.IsCancellationRequested);
        Assert.Equal(1, calls);                                           // the second waits until the first has stopped
        Assert.False(second.IsCompleted);

        release.SetResult();
        await second;
        await first;
        Assert.Equal((2, 1), (calls, most));
        Assert.Equal(1, vm.RangeReads);                                   // the cancelled load never read
        Assert.Equal(10m, vm.Summary!.NetSales);
        Assert.False(vm.IsLoading);
    }

    [Fact]
    public async Task Closing_cancels_the_load_and_the_match_and_stops_loading()
    {
        var erpToken = CancellationToken.None;
        var answer = new TaskCompletionSource<IReadOnlyList<ErpBill>>();
        var asked = new TaskCompletionSource();
        var ctx = f.Ctx with { ErpMatch = (_, _, _, ct) => { erpToken = ct; asked.SetResult(); return answer.Task; } };
        ctx.Receipts.Save(Bill("B1", 10m, [new ReceiptPayment(Cash, 10m)], At(10, 7, 9)));
        var vm = NewVm(ctx);
        await Load(vm);
        var matching = vm.LoadMatchCommand.ExecuteAsync(null);
        await asked.Task;                                                 // ERPNext is being read

        var loadToken = CancellationToken.None;
        vm.BeforeQuery = async ct => { loadToken = ct; await Task.Delay(Timeout.Infinite, ct); };
        vm.Close();
        Assert.True(erpToken.IsCancellationRequested);
        answer.SetResult([]);
        await matching;
        Assert.Empty(vm.MatchRows);

        vm.Payment = PaymentFilter.Card;                                  // after closing nothing loads
        vm.RefreshCommand.Execute(null);
        await vm.LoadTask;
        Assert.Equal(1, vm.RangeReads);
        Assert.False(loadToken.CanBeCanceled);                            // the hook never ran
    }

    [Fact]
    public async Task Closing_during_a_load_cancels_it()
    {
        var vm = NewVm();
        var entered = new TaskCompletionSource();
        var token = CancellationToken.None;
        vm.BeforeQuery = async ct => { token = ct; entered.SetResult(); await Task.Delay(Timeout.Infinite, ct); };
        vm.RefreshCommand.Execute(null);
        await entered.Task;

        vm.Close();
        await vm.LoadTask;

        Assert.True(token.IsCancellationRequested);
        Assert.Null(vm.Summary);
        Assert.Equal(0, vm.RangeReads);
    }

    [Fact]
    public async Task Opening_while_open_brings_it_to_the_front_without_a_pin_or_a_load()
    {
        f.Dialogs.ReportsOpen = true;
        f.Dialogs.Pins.Enqueue("9999");

        await ReportsViewModel.OpenAsync(f.Ctx, f.Session);

        Assert.Equal(1, f.Dialogs.ReportsBroughtToFront);
        Assert.Empty(f.Dialogs.Reports);
        Assert.Single(f.Dialogs.Pins);                                    // no PIN was asked
        Assert.Empty(Approvals(f.Ctx));
    }

    [Fact]
    public async Task The_match_covers_at_most_62_days()
    {
        var erpCalls = 0;
        var ctx = f.Ctx with { ErpMatch = (_, _, _, _) => { erpCalls++; return Task.FromResult<IReadOnlyList<ErpBill>>([]); } };
        var vm = NewVm(ctx);
        vm.From = new DateOnly(2026, 8, 6);
        vm.To = new DateOnly(2026, 10, 7);                                // 63 days
        await Load(vm);

        await vm.LoadMatchCommand.ExecuteAsync(null);
        Assert.Equal(0, erpCalls);
        Assert.Equal("The ERPNext check covers up to 62 days at a time — choose a shorter period", vm.Message);

        vm.From = new DateOnly(2026, 8, 7);                               // 62 days
        await vm.LoadTask;
        await vm.LoadMatchCommand.ExecuteAsync(null);
        Assert.Equal(1, erpCalls);
        Assert.Equal("", vm.Message);
        Assert.Contains("62 days", vm.MatchNote);
        Assert.Contains("a shift still open shows its bills as not consolidated until the shift closes", vm.MatchNote);
        Assert.Contains("bills whose change ERPNext did not record", vm.MatchNote);
    }

    [Fact]
    public async Task The_match_uses_the_bills_already_read_and_shows_the_tills_rounding()
    {
        var ctx = f.Ctx with
        {
            ErpMatch = (_, _, _, _) => Task.FromResult<IReadOnlyList<ErpBill>>(
                [new ErpBill("B1", "POS Invoice", new DateOnly(2026, 10, 7), 1, 10.1m, "Consolidated", false, 0m)]),
        };
        ctx.Receipts.Save(Bill("B1", 10.1m, [new ReceiptPayment(Cash, 10m)], At(10, 7, 9)) with { RoundingDifference = -0.1m });
        var vm = NewVm(ctx);
        await Load(vm);

        await vm.LoadMatchCommand.ExecuteAsync(null);

        Assert.Equal(1, vm.RangeReads);
        var day = Assert.Single(vm.MatchRows);
        Assert.Equal((0m, -0.1m), (day.Difference, day.TillRounding));
        vm.SelectedReport = ReportsViewModel.MatchReport;
        await vm.ExportCommand.ExecuteAsync(null);
        var sheet = Assert.Single(exporter.Saved[^1].Export.Sheets);
        Assert.Equal(-0.1m, sheet.Rows[0][sheet.Header.ToList().IndexOf("Till rounding")]);
        Assert.Contains("Bills whose change ERPNext did not record", sheet.Header);
    }

    [Fact]
    public async Task Exporting_the_match_tab_needs_a_match_for_this_period()
    {
        var ctx = f.Ctx with
        {
            ErpMatch = (_, _, _, _) => Task.FromResult<IReadOnlyList<ErpBill>>(
                [new ErpBill("B1", "POS Invoice", new DateOnly(2026, 10, 7), 1, 10m, "Consolidated", false, 0m)]),
        };
        ctx.Receipts.Save(Bill("B1", 10m, [new ReceiptPayment(Cash, 10m)], At(10, 7, 9)));
        var vm = NewVm(ctx);
        await Load(vm);
        vm.SelectedReport = ReportsViewModel.MatchReport;

        await vm.ExportCommand.ExecuteAsync(null);                       // never checked
        Assert.Empty(exporter.Saved);
        Assert.Equal(ReportsViewModel.MatchFirst, vm.Message);

        await vm.LoadMatchCommand.ExecuteAsync(null);
        vm.From = new DateOnly(2026, 10, 1);                              // another period: the match is for the old one
        await vm.LoadTask;
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Empty(exporter.Saved);

        await vm.LoadMatchCommand.ExecuteAsync(null);
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Equal("ERPNext match", Assert.Single(Assert.Single(exporter.Saved).Export.Sheets).Sheet);
    }

    [Fact]
    public async Task The_item_export_says_which_search_and_department_narrowed_it()
    {
        f.Ctx.Receipts.Save(Bill("B1", 10m, [new ReceiptPayment(Cash, 10m)], At(10, 7, 9)));
        f.Ctx.Receipts.Save(Bill("B2", 3m, [new ReceiptPayment(Cash, 3m)], At(10, 7, 9), item: "000089"));
        var vm = NewVm();
        await Load(vm);
        vm.SelectedReport = ReportsViewModel.ItemReport;
        vm.ItemSearch = " mil ";
        vm.Department = "Dairy";

        await vm.ExportCommand.ExecuteAsync(null);

        var export = exporter.Saved[^1].Export;
        Assert.Equal(["Item search: mil", "Department: Dairy"], export.Notes[ReportsViewModel.ItemReport]);
        Assert.Equal("MILK", Assert.Single(Assert.Single(export.Sheets).Rows)[0]);

        vm.ItemSearch = "";
        vm.Department = null;
        await vm.ExportAllCommand.ExecuteAsync(null);
        Assert.Equal(["Item search: none", "Department: All"], exporter.Saved[^1].Export.Notes[ReportsViewModel.ItemReport]);
    }

    [Fact]
    public async Task Print_summary_includes_the_deliveries_still_unpaid()
    {
        f.Ctx.Deliveries.Add(new Delivery("D1", DeliveryStatus.Open, At(10, 7, 8), "S1", "simran", "Simran", "Counter 2",
            Bill("D1", 20m, [], At(10, 7, 8)), 20m, 0m));
        var vm = NewVm();
        await Load(vm);

        vm.PrintSummaryCommand.Execute(null);

        var printed = Assert.Single(f.Output.ReportSummaries);
        Assert.Equal((1, 20m), (printed.DeliveriesUnpaid, printed.DeliveriesUnpaidWorth));
    }

    private sealed class FakeExporter : IReportExporter
    {
        public List<(ReportExport Export, string Folder)> Saved { get; } = [];
        public bool Fail { get; set; }

        public string Save(ReportExport export, string folder)
        {
            if (Fail) throw new IOException("Disk full");
            Saved.Add((export, folder));
            return Path.Combine(folder, export.FileName);
        }
    }
}
