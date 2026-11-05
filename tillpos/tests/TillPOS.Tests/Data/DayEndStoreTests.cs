using TillPOS.Core.Sales;
using TillPOS.Core.Shifts;
using TillPOS.Data;

namespace TillPOS.Tests.Data;

public sealed class DayEndStoreTests : IDisposable
{
    private static readonly DateTimeOffset At = new(2026, 11, 3, 6, 0, 0, TimeSpan.FromHours(4));
    private readonly TempDb temp = new();
    private readonly ShiftStore shifts;
    private readonly DayEndStore store;

    public DayEndStoreTests()
    {
        shifts = new ShiftStore(temp.Db);
        store = new DayEndStore(temp.Db);
    }

    public void Dispose() => temp.Dispose();

    private void OpenShift(string id, DateTimeOffset at) =>
        shifts.Open(new ShiftOpening(id, "c", "", at, [new ReceiptPayment("Cash", 100m)]));

    private void CloseShift(string id, DateTimeOffset at) =>
        shifts.Close(new ShiftClosing(id, at, [new ShiftModeSummary("Cash", 100m, 110m, 110m, 0m)], 1, 0, 10m, 9.52m, 0.48m));

    private void Worked(string id, int hour)
    {
        OpenShift(id, At.AddHours(hour));
        CloseShift(id, At.AddHours(hour + 1));
    }

    private static DayEndReportData Data(params string[] shiftIds) => new(At, At.AddHours(8),
        shiftIds.Select(id => new DayEndShift(id, "A", "A", "Counter 1", At, At.AddHours(1), [new ShiftModeSummary("Cash", 100m, 110m, 110m, 0m)])).ToList(),
        new ShiftReportDetails("first", "last", 1, 0, 10m, 0m, 10m, 0m, 0m, 10m, 0.48m, 9.52m, [new NamedAmount("Cash", 10m)], [],
            [new CashierSales("A", 1, 10m, [new NamedAmount("Cash", 10m)])], new ShiftActivity(0, 0, 0, 0, 0m, 0, 0m, 0, 0, Reprints: 2)),
        1, 5m, 2, 6m);

    [Fact]
    public void Closed_shifts_wait_for_the_next_day_end_oldest_first()
    {
        Worked("B", 8);
        Worked("A", 0);

        Assert.Equal(["A", "B"], store.ShiftsToReport().Select(s => s.Opening.ClientId));
    }

    [Fact]
    public void An_open_shift_is_not_ready_for_a_day_end()
    {
        Worked("A", 0);
        OpenShift("B", At.AddHours(8));

        Assert.Equal(["A"], store.ShiftsToReport().Select(s => s.Opening.ClientId));
    }

    [Fact]
    public void Recording_a_day_end_takes_only_its_shifts_off_the_waiting_list()
    {
        Worked("A", 0);
        Worked("B", 2);

        store.Record(At.AddHours(9), "Bibek Poudel", Data("A"));

        Assert.Equal(["B"], store.ShiftsToReport().Select(s => s.Opening.ClientId));
    }

    [Fact]
    public void The_next_day_starts_empty_and_new_shifts_join_it()
    {
        Worked("A", 0);
        store.Record(At.AddHours(9), "Bibek Poudel", Data("A"));
        Assert.Empty(store.ShiftsToReport());

        Worked("C", 24);

        Assert.Equal(["C"], store.ShiftsToReport().Select(s => s.Opening.ClientId));
    }

    [Fact]
    public void The_last_day_end_comes_back_whole_for_a_reprint()
    {
        Assert.Null(store.Latest());
        Worked("A", 0);
        Worked("B", 2);
        store.Record(At.AddHours(9), "First Sup", Data("A"));
        store.Record(At.AddHours(33), "Bibek Poudel", Data("B"));

        var last = store.Latest()!;

        Assert.Equal("Bibek Poudel", last.RunBy);
        Assert.Equal(At.AddHours(33), last.RanAt);
        Assert.Equal("B", Assert.Single(last.Data.Shifts).ClientId);
        Assert.Equal(10m, last.Data.Totals.NetSales);
        Assert.Equal(2, last.Data.Totals.Activity.Reprints);
        Assert.Equal(1, last.Data.DeliveriesPaid);
        Assert.Equal(2, last.Data.DeliveriesOut);
    }
}
