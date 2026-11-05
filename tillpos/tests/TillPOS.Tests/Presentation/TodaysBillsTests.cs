using TillPOS.Core.Sales;
using TillPOS.Core.Shifts;
using TillPOS.Presentation;
using TillPOS.Tests.Fakes;
using static TillPOS.Tests.TestUtil;

namespace TillPOS.Tests.Presentation;

/// <summary>Today's bills: any cashier can look through today's bills on this till and reprint a copy. Nothing else.</summary>
public sealed class TodaysBillsTests : IDisposable
{
    private const string ShiftId = "TILL2-SHIFT-20261007080000";
    private readonly PresentationFixture f = new();

    public TodaysBillsTests() => f.LogInWithOpenShift();

    public void Dispose() => f.Dispose();

    private Receipt Bill(string id, DateTimeOffset at, decimal total, ReceiptKind kind = ReceiptKind.Sale, string cashier = "Simran", string mode = "Cash Counter 2",
        bool delivery = false)
    {
        var receipt = new Receipt(id, kind, null, ShiftId, "simran", at, [], total, total, 0m, total, false, 0m, 0m, [new ReceiptPayment(mode, total)], 0m, 0m, null)
        {
            CashierName = cashier,
            IsDelivery = delivery,
        };
        f.Ctx.Receipts.Save(receipt);
        return receipt;
    }

    private TodaysBillsViewModel Open() => new(f.Ctx, f.Session);

    private DateTimeOffset Today(int hour, int minute = 0) => new(2026, 10, 7, hour, minute, 0, TimeSpan.FromHours(4));

    [Fact]
    public void It_lists_todays_bills_newest_first_and_not_yesterdays()
    {
        Bill("A-OLD", Today(9).AddDays(-1), 1m);
        Bill("B-MORNING", Today(8), 10m);
        Bill("C-LATER", Today(9, 30), 20m);

        var vm = Open();

        Assert.Equal(["C-LATER", "B-MORNING"], vm.Bills.Select(b => b.ClientId));
        Assert.Equal("C-LATER", vm.Selected!.ClientId);
    }

    [Fact]
    public void The_day_starts_at_midnight_shop_time_whatever_the_pc_clock_says()
    {
        // 23:30 UAE yesterday is 00:30 on the PC's Pakistan clock today: it is still yesterday's bill.
        Bill("YESTERDAY", new DateTimeOffset(2026, 10, 7, 0, 30, 0, TimeSpan.FromHours(5)), 1m);
        Bill("TODAY", new DateTimeOffset(2026, 10, 7, 1, 30, 0, TimeSpan.FromHours(5)), 2m);

        Assert.Equal("TODAY", Assert.Single(Open().Bills).ClientId);
    }

    [Fact]
    public void A_row_shows_the_time_type_cashier_amount_and_payment()
    {
        Bill("S", Today(9, 5), M("12.50"), cashier: "Sajjad Ali");
        Bill("R", Today(9, 6), M("-3.25"), kind: ReceiptKind.Return);
        Bill("D", Today(9, 7), M("8.00"), delivery: true, mode: "Credit Card");

        var rows = Open().Bills.ToDictionary(b => b.ClientId);

        Assert.Equal("09:05", rows["S"].Time);
        Assert.Equal("Sale", rows["S"].Kind);
        Assert.Equal("Sajjad Ali", rows["S"].Cashier);
        Assert.Equal("12.50", rows["S"].Amount);
        Assert.Equal("Cash Counter 2", rows["S"].PaidBy);
        Assert.Equal("Return", rows["R"].Kind);
        Assert.Equal("-3.25", rows["R"].Amount);
        Assert.Equal("Delivery", rows["D"].Kind);
        Assert.Equal("Credit Card", rows["D"].PaidBy);
    }

    [Fact]
    public void Search_finds_a_bill_by_number_or_amount()
    {
        Bill("TILL2-20261007090000-000041", Today(9), M("12.50"));
        Bill("TILL2-20261007091000-000042", Today(9, 10), M("7.25"));
        var vm = Open();

        vm.SearchText = "000041";
        Assert.Equal("TILL2-20261007090000-000041", Assert.Single(vm.Bills).ClientId);
        Assert.Equal("TILL2-20261007090000-000041", vm.Selected!.ClientId);

        vm.SearchText = "7.25";
        Assert.Equal("TILL2-20261007091000-000042", Assert.Single(vm.Bills).ClientId);

        vm.SearchText = "";
        Assert.Equal(2, vm.Bills.Count);

        vm.SearchText = "nothing like this";
        Assert.Empty(vm.Bills);
        Assert.Null(vm.Selected);
    }

    [Fact]
    public void Reprint_prints_a_copy_without_opening_the_drawer()
    {
        var bill = Bill("S", Today(9), 10m);
        var vm = Open();

        vm.ReprintSelectedCommand.Execute(null);

        var printed = Assert.Single(f.Output.Printed);
        Assert.Equal(bill.ClientId, printed.Receipt.ClientId);
        Assert.False(printed.OpenDrawer);
        Assert.True(printed.Copy);
        Assert.Contains("S", vm.Message);
    }

    [Fact]
    public void A_reprint_is_counted_on_the_report()
    {
        Bill("S", Today(9), 10m);
        var vm = Open();

        vm.ReprintSelectedCommand.Execute(null);
        vm.ReprintSelectedCommand.Execute(null);

        Assert.Equal(2, f.Ctx.Shifts.Events(ShiftId).Count(e => e.Kind == ShiftEventKind.Reprint));
    }

    [Fact]
    public void A_printer_failure_says_so_and_is_not_counted()
    {
        Bill("S", Today(9), 10m);
        var vm = Open();
        f.Output.Fail = true;

        vm.ReprintSelectedCommand.Execute(null);

        Assert.Contains("Printer offline", vm.Message);
        Assert.Empty(f.Ctx.Shifts.Events(ShiftId));
    }

    [Fact]
    public void Viewing_shows_the_bill_as_a_copy_and_prints_nothing_until_asked()
    {
        var bill = Bill("S", Today(9), 10m);
        var vm = Open();

        vm.ViewSelectedCommand.Execute(null);

        Assert.Equal(bill.ClientId, Assert.Single(f.Dialogs.Receipts).Receipt.ClientId);
        Assert.Empty(f.Output.Printed);

        Assert.Null(f.Dialogs.LastReprint!());      // "Print again" in the popup
        Assert.True(Assert.Single(f.Output.Printed).Copy);
        Assert.Single(f.Ctx.Shifts.Events(ShiftId));
    }

    [Fact]
    public void With_nothing_selected_the_buttons_do_nothing()
    {
        var vm = Open();

        vm.ReprintSelectedCommand.Execute(null);
        vm.ViewSelectedCommand.Execute(null);

        Assert.Empty(f.Output.Printed);
        Assert.Empty(f.Dialogs.Receipts);
    }

    [Fact]
    public void A_store_failure_gives_a_message_not_a_crash()
    {
        f.Temp.Dispose();    // the database is gone

        var vm = Open();

        Assert.Empty(vm.Bills);
        Assert.Contains("Could not", vm.Message);
    }

    [Fact]
    public void The_sale_screen_opens_it_without_touching_the_bill()
    {
        var sale = new SaleViewModel(f.Ctx, f.Session, new SupervisorGate(f.Ctx, f.Session), (_, _) => "payment", () => "login");
        sale.Scan("111");
        TodaysBillsViewModel? shown = null;
        f.Dialogs.OnTodaysBills = vm => shown = vm;

        sale.TodaysBillsCommand.Execute(null);

        Assert.NotNull(shown);
        Assert.Single(sale.Cart.Lines);
    }

    [Fact]
    public void Reprint_last_is_counted_too_when_it_is_a_copy()
    {
        Bill("S", Today(9), 10m);
        f.Ctx.Kv.SetValue(SaleViewModel.LastReceiptKey, "S|1");
        var sale = new SaleViewModel(f.Ctx, f.Session, new SupervisorGate(f.Ctx, f.Session), (_, _) => "payment", () => "login");

        sale.ReprintLast();

        Assert.Single(f.Ctx.Shifts.Events(ShiftId), e => e.Kind == ShiftEventKind.Reprint);
    }

    [Fact]
    public void Reprint_last_of_a_bill_that_never_printed_is_not_a_copy_and_not_counted()
    {
        Bill("S", Today(9), 10m);
        f.Ctx.Kv.SetValue(SaleViewModel.LastReceiptKey, "S|0");
        var sale = new SaleViewModel(f.Ctx, f.Session, new SupervisorGate(f.Ctx, f.Session), (_, _) => "payment", () => "login");

        sale.ReprintLast();

        Assert.Empty(f.Ctx.Shifts.Events(ShiftId));
    }
}
