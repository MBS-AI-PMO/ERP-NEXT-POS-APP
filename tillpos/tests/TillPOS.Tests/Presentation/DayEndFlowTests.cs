using TillPOS.Core.Sales;
using TillPOS.Core.Shifts;
using TillPOS.Presentation;
using static TillPOS.Tests.TestUtil;

namespace TillPOS.Tests.Presentation;

/// <summary>The Day End button on the login screen: supervisor PIN, close any open shift (blind count), then the Z report over
/// every shift since the last Day End.</summary>
public sealed class DayEndFlowTests : IDisposable
{
    private const string SupPin = "9999";
    private readonly PresentationFixture f = new();
    private readonly object saleMarker = new();

    public void Dispose() => f.Dispose();

    private LoginViewModel Login() => new(f.Ctx, f.Session, () => saleMarker);

    private ShiftOpening Open(string id, string cashierName, DateTimeOffset at) =>
        new(id, cashierName.ToLowerInvariant(), PresentationFixture.CounterTwo.PosProfile, at, [new ReceiptPayment("Cash Counter 2", 200m)])
        {
            CashierName = cashierName,
            CounterName = "Counter 2",
            CashMode = "Cash Counter 2",
            CardMode = "Credit Card",
        };

    private void Bill(string id, string shift, string cashierName, decimal total, DateTimeOffset at) =>
        f.Ctx.Receipts.Save(new Receipt(id, ReceiptKind.Sale, null, shift, cashierName.ToLowerInvariant(), at,
            [new ReceiptLine(1, "MILK", "Milk", null, "PCS", 1m, 1m, total, total, total, null, null, false, null)],
            total, total, 0m, total, false, 0m, 0m, [new ReceiptPayment("Cash Counter 2", total)], 0m, 0m, null) { CashierName = cashierName });

    /// <summary>A shift worked and closed: one cash bill of <paramref name="total"/>, counted exactly.</summary>
    private void WorkedShift(string id, string cashierName, decimal total, DateTimeOffset at)
    {
        var opening = Open(id, cashierName, at);
        f.Ctx.Shifts.Open(opening);
        Bill(id + "-BILL", id, cashierName, total, at.AddMinutes(5));
        f.Ctx.Shifts.Close(new ShiftClosing(id, at.AddHours(8),
            [new ShiftModeSummary("Cash Counter 2", 200m, 200m + total, 200m + total, 0m), new ShiftModeSummary("Credit Card", 0m, 0m, 0m, 0m)],
            1, 0, total, total, 0m) { ClosedByName = cashierName });
    }

    private async Task PressDayEnd()
    {
        f.Dialogs.Pins.Enqueue(SupPin);
        await Login().DayEndCommand.ExecuteAsync(null);
    }

    private DateTimeOffset Morning => f.Clock.Now.AddHours(-4);   // 06:00 on the fixture's day

    [Fact]
    public async Task It_needs_a_supervisor_pin()
    {
        WorkedShift("S1", "Sajjad", 100m, Morning);
        f.Dialogs.Pins.Enqueue("1111");   // a cashier's PIN

        await Login().DayEndCommand.ExecuteAsync(null);

        Assert.Empty(f.Output.DayEnds);
        Assert.Single(f.Ctx.DayEnds.ShiftsToReport());
    }

    [Fact]
    public async Task All_the_shifts_since_the_last_day_end_are_on_one_report_with_every_cashier()
    {
        WorkedShift("S1", "Sajjad", 100m, Morning.AddHours(-8));
        WorkedShift("S2", "Bibek", 50m, Morning);

        await PressDayEnd();

        var printed = Assert.Single(f.Output.DayEnds);
        Assert.False(printed.Copy);
        Assert.Equal("Supervisor", printed.RunBy);
        Assert.Equal(["Sajjad", "Bibek"], printed.Data.Shifts.Select(s => s.Cashier));
        Assert.Equal(["Sajjad", "Bibek"], printed.Data.Totals.Cashiers.Select(c => c.Cashier));
        Assert.Equal(150m, printed.Data.Totals.NetSales);
        Assert.Empty(f.Ctx.DayEnds.ShiftsToReport());
    }

    [Fact]
    public async Task An_open_shift_goes_through_the_blind_count_first_then_the_report_prints()
    {
        WorkedShift("S1", "Sajjad", 100m, Morning.AddHours(-8));
        f.Ctx.Shifts.Open(Open("S2", "Bibek", Morning));
        Bill("S2-BILL", "S2", "Bibek", 50m, Morning.AddMinutes(5));

        await PressDayEnd();

        // Not printed yet: the supervisor counts the drawer of the open shift, whoever opened it.
        Assert.Empty(f.Output.DayEnds);
        var close = Assert.IsType<CloseShiftViewModel>(f.Navigator.Current);
        Assert.Equal("Supervisor", f.Session.Cashier!.Name);
        Assert.Equal("S2", f.Session.Shift!.ClientId);

        close.UseTotalInstead.Text = "250";
        close.CardTotal.Text = "0";
        f.Dialogs.Pins.Enqueue(SupPin);
        await close.CloseCommand.ExecuteAsync(null);

        Assert.Null(f.Ctx.Shifts.Current());
        Assert.Single(f.Output.ShiftReports);      // the shift's own report
        var printed = Assert.Single(f.Output.DayEnds);
        Assert.Equal(["Sajjad", "Bibek"], printed.Data.Shifts.Select(s => s.Cashier));
        Assert.Equal(150m, printed.Data.Totals.NetSales);
        Assert.IsType<LoginViewModel>(f.Navigator.Current);
        Assert.Null(f.Session.Cashier);
    }

    [Fact]
    public async Task Going_back_from_the_count_leaves_the_shift_open_and_prints_nothing()
    {
        f.Ctx.Shifts.Open(Open("S2", "Bibek", Morning));
        await PressDayEnd();
        var close = Assert.IsType<CloseShiftViewModel>(f.Navigator.Current);

        close.BackCommand.Execute(null);

        Assert.NotNull(f.Ctx.Shifts.Current());
        Assert.Empty(f.Output.DayEnds);
        Assert.IsType<LoginViewModel>(f.Navigator.Current);
        Assert.Null(f.Session.Cashier);
        Assert.Null(f.Session.Shift);
    }

    [Fact]
    public async Task Bills_on_hold_stop_it_before_the_count()
    {
        f.Ctx.Shifts.Open(Open("S2", "Bibek", Morning));
        var cart = new Cart(f.Ctx.NewSaleContextFor("Al Ain Counter 2"));
        cart.AddBarcode("111");
        f.Ctx.Held.Hold(cart, "Held", f.Clock.Now);

        await PressDayEnd();

        Assert.IsNotType<CloseShiftViewModel>(f.Navigator.Current);
        Assert.NotNull(f.Ctx.Shifts.Current());
        Assert.Contains(f.Dialogs.Infos, i => i.Contains("on hold"));
        Assert.Empty(f.Output.DayEnds);
    }

    [Fact]
    public async Task An_unfinished_bill_stops_it_before_the_count()
    {
        f.Ctx.Shifts.Open(Open("S2", "Bibek", Morning));
        f.Ctx.Kv.SetValue(SaleViewModel.AutosaveKey, """[{"ItemCode":"MILK","Uom":"PCS","Qty":1,"Barcode":null,"FromScaleLabel":false}]""");

        await PressDayEnd();

        Assert.IsNotType<CloseShiftViewModel>(f.Navigator.Current);
        Assert.NotNull(f.Ctx.Shifts.Current());
        Assert.Contains(f.Dialogs.Infos, i => i.Contains("unfinished bill"));
    }

    [Fact]
    public async Task An_empty_autosave_does_not_stop_it()
    {
        f.Ctx.Shifts.Open(Open("S2", "Bibek", Morning));
        f.Ctx.Kv.SetValue(SaleViewModel.AutosaveKey, "[]");

        await PressDayEnd();

        Assert.IsType<CloseShiftViewModel>(f.Navigator.Current);
    }

    [Fact]
    public async Task A_missed_day_end_warns_and_No_changes_nothing()
    {
        WorkedShift("S1", "Sajjad", 100m, Morning.AddDays(-2));
        WorkedShift("S2", "Bibek", 50m, Morning);
        f.Dialogs.ConfirmAnswers.Enqueue(false);

        await PressDayEnd();

        Assert.Contains(f.Dialogs.Confirms, c => c.Contains("05/10/2026"));
        Assert.Empty(f.Output.DayEnds);
        Assert.Equal(2, f.Ctx.DayEnds.ShiftsToReport().Count);
    }

    [Fact]
    public async Task A_missed_day_end_can_still_be_printed_after_the_warning()
    {
        WorkedShift("S1", "Sajjad", 100m, Morning.AddDays(-2));
        WorkedShift("S2", "Bibek", 50m, Morning);
        f.Dialogs.ConfirmAnswers.Enqueue(true);

        await PressDayEnd();

        Assert.Equal(2, Assert.Single(f.Output.DayEnds).Data.Shifts.Count);
    }

    [Fact]
    public async Task One_working_day_gives_no_warning()
    {
        WorkedShift("S1", "Sajjad", 100m, Morning);
        WorkedShift("S2", "Bibek", 50m, Morning.AddHours(8));

        await PressDayEnd();

        Assert.Empty(f.Dialogs.Confirms);
        Assert.Single(f.Output.DayEnds);
    }

    [Fact]
    public async Task A_printer_failure_keeps_the_report_saved_for_a_reprint()
    {
        WorkedShift("S1", "Sajjad", 100m, Morning);
        f.Output.Fail = true;

        await PressDayEnd();

        Assert.Empty(f.Ctx.DayEnds.ShiftsToReport());
        Assert.Contains(f.Dialogs.Infos, i => i.Contains("did not print"));

        f.Output.Fail = false;
        f.Dialogs.ConfirmAnswers.Enqueue(true);
        await PressDayEnd();

        Assert.True(Assert.Single(f.Output.DayEnds).Copy);
    }

    [Fact]
    public async Task With_nothing_new_it_offers_a_copy_of_the_last_report()
    {
        WorkedShift("S1", "Sajjad", 100m, Morning);
        await PressDayEnd();
        f.Dialogs.ConfirmAnswers.Enqueue(true);

        await PressDayEnd();

        Assert.Equal(2, f.Output.DayEnds.Count);
        var copy = f.Output.DayEnds[1];
        Assert.True(copy.Copy);
        Assert.Equal(100m, copy.Data.Totals.NetSales);
        Assert.Equal(f.Output.DayEnds[0].RanAt, copy.RanAt);
    }

    [Fact]
    public async Task With_nothing_at_all_it_says_so()
    {
        await PressDayEnd();

        Assert.Empty(f.Output.DayEnds);
        Assert.Contains(f.Dialogs.Infos, i => i.Contains("No shift"));
    }

    [Fact]
    public async Task The_next_day_end_covers_only_the_new_shifts()
    {
        WorkedShift("S1", "Sajjad", 100m, Morning);
        await PressDayEnd();
        WorkedShift("S2", "Bibek", 50m, Morning.AddHours(9));

        await PressDayEnd();

        var second = f.Output.DayEnds[1];
        Assert.Equal("Bibek", Assert.Single(second.Data.Shifts).Cashier);
        Assert.Equal(50m, second.Data.Totals.NetSales);
    }

    [Fact]
    public async Task Deliveries_paid_in_the_shifts_are_added_up()
    {
        var opening = Open("S1", "Sajjad", Morning);
        f.Ctx.Shifts.Open(opening);
        f.Ctx.Receipts.Save(new Receipt("D1", ReceiptKind.Sale, null, "S1", "sajjad", Morning.AddMinutes(1),
            [new ReceiptLine(1, "MILK", "Milk", null, "PCS", 1m, 1m, M("20"), M("20"), M("20"), null, null, false, null)], M("20"), M("20"), 0m, M("20"), false, 0m, 0m,
            [new ReceiptPayment("Cash Counter 2", M("20"))], 0m, 0m, null) { IsDelivery = true });
        f.Ctx.Shifts.Close(new ShiftClosing("S1", Morning.AddHours(8), [new ShiftModeSummary("Cash Counter 2", 200m, 220m, 220m, 0m)], 1, 0, 20m, 20m, 0m));

        await PressDayEnd();

        var printed = Assert.Single(f.Output.DayEnds);
        Assert.Equal(1, printed.Data.DeliveriesPaid);
        Assert.Equal(20m, printed.Data.DeliveriesPaidTotal);
    }
}
