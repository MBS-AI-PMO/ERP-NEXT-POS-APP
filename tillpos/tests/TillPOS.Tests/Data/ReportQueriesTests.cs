using Microsoft.Data.Sqlite;
using TillPOS.Core.Sales;
using TillPOS.Core.Security;
using TillPOS.Core.Shifts;
using TillPOS.Data;

namespace TillPOS.Tests.Data;

public sealed class ReportQueriesTests : IDisposable
{
    private static readonly DateTimeOffset Day = new(2026, 12, 10, 0, 0, 0, TimeSpan.FromHours(4));
    private readonly TempDb temp = new();

    public void Dispose() => temp.Dispose();

    private static Receipt Bill(string id, DateTimeOffset at) => new(id, ReceiptKind.Sale, null, "S1", "simran", at,
        [new ReceiptLine(1, "MILK", "Milk", "111", "PCS", 1m, 1m, 5m, 5m, 5m, null, null, false, null)],
        5m, 5m, 0m, 5m, false, 0m, 0m, [], 0m, 0m, null);

    private static Delivery Delivery(string id, DeliveryStatus status, DateTimeOffset at) =>
        new(id, status, at, "S1", "simran", "Simran", "Counter 2", Bill(id, at), 5m, 5m);

    private static ShiftClosing Closing(string id, DateTimeOffset at) =>
        new(id, at, [new ShiftModeSummary("Cash", 100m, 110m, 110m, 0m)], 1, 0, 10m, 9.52m, 0.48m);

    [Fact]
    public void Between_returns_bills_in_range_oldest_first_and_excludes_the_end()
    {
        var store = new ReceiptStore(temp.Db);
        store.Save(Bill("B", Day.AddHours(10)));
        store.Save(Bill("A", Day.AddHours(9)));
        store.Save(Bill("BEFORE", Day.AddSeconds(-1)));
        store.Save(Bill("END", Day.AddDays(1)));

        Assert.Equal(["A", "B"], store.Between(Day, Day.AddDays(1)).Select(r => r.ClientId));
        Assert.Equal(["A"], store.Between(Day.AddHours(9), Day.AddHours(10)).Select(r => r.ClientId));
    }

    [Fact]
    public void EachBetween_streams_the_same_bills_as_Between()
    {
        var store = new ReceiptStore(temp.Db);
        store.Save(Bill("B", Day.AddHours(10)));
        store.Save(Bill("A", Day.AddHours(9)));
        store.Save(Bill("BEFORE", Day.AddSeconds(-1)));
        store.Save(Bill("END", Day.AddDays(1)));

        var seen = new List<string>();
        store.EachBetween(Day, Day.AddDays(1), r => seen.Add(r.ClientId), CancellationToken.None);

        Assert.Equal(["A", "B"], seen);
        var streamed = StreamAll(store);
        var listed = store.Between(Day, Day.AddDays(1));
        Assert.Equal(listed.Select(r => (r.ClientId, r.GrandTotal, r.Lines.Count)), streamed.Select(r => (r.ClientId, r.GrandTotal, r.Lines.Count)));
    }

    private static List<Receipt> StreamAll(ReceiptStore store)
    {
        var all = new List<Receipt>();
        store.EachBetween(Day, Day.AddDays(1), all.Add, CancellationToken.None);
        return all;
    }

    [Fact]
    public void EachBetween_stops_inside_the_read_when_cancelled()
    {
        var store = new ReceiptStore(temp.Db);
        for (var i = 0; i < 10; i++) store.Save(Bill($"B{i}", Day.AddMinutes(i)));
        using var cts = new CancellationTokenSource();
        var seen = 0;

        Assert.Throws<OperationCanceledException>(() => store.EachBetween(Day, Day.AddDays(1), _ =>
        {
            if (++seen == 3) cts.Cancel();                              // cancelled part-way through the rows
        }, cts.Token));

        Assert.Equal(3, seen);
        Assert.Throws<OperationCanceledException>(() => store.EachBetween(Day, Day.AddDays(1), _ => seen++, cts.Token));
        Assert.Equal(3, seen);
    }

    [Fact]
    public void ShiftsOverlapping_includes_a_shift_open_across_midnight_and_the_open_shift()
    {
        var shifts = new ShiftStore(temp.Db);
        shifts.Open(new ShiftOpening("OLD", "c", "", Day.AddDays(-3), [new ReceiptPayment("Cash", 1m)]));
        shifts.Close(Closing("OLD", Day.AddDays(-3).AddHours(8)));
        shifts.Open(new ShiftOpening("NIGHT", "c", "", Day.AddHours(-2), [new ReceiptPayment("Cash", 1m)]));
        shifts.Close(Closing("NIGHT", Day.AddHours(6)));
        shifts.Open(new ShiftOpening("RUNNING", "c", "", Day.AddHours(7), [new ReceiptPayment("Cash", 1m)]));

        var rows = shifts.ShiftsOverlapping(Day, Day.AddDays(1));

        Assert.Equal(["NIGHT", "RUNNING"], rows.Select(r => r.Opening.ClientId));
        Assert.NotNull(rows[0].Closing);
        Assert.Null(rows[1].Closing);
        Assert.Empty(shifts.ShiftsOverlapping(Day.AddDays(-10), Day.AddDays(-5)));
    }

    [Fact]
    public void CreatedBefore_returns_open_paid_and_cancelled()
    {
        var store = new DeliveryStore(temp.Db, new ReceiptStore(temp.Db));
        store.Add(Delivery("D1", DeliveryStatus.Open, Day.AddHours(1)));
        store.Add(Delivery("D2", DeliveryStatus.Open, Day.AddHours(2)));
        store.Add(Delivery("D3", DeliveryStatus.Open, Day.AddHours(3)));
        store.Add(Delivery("D4", DeliveryStatus.Open, Day.AddDays(2)));
        Assert.True(store.Cancel("D2", Day.AddHours(4), "sup", "Refused"));
        Assert.True(store.Pay(Bill("D3", Day.AddHours(3)), Day.AddHours(5), "simran"));

        var rows = store.CreatedBefore(Day.AddDays(1));

        Assert.Equal(["D1", "D2", "D3"], rows.Select(d => d.ClientId));
        Assert.Equal([DeliveryStatus.Open, DeliveryStatus.Cancelled, DeliveryStatus.Paid], rows.Select(d => d.Status));
    }

    [Fact]
    public void Approvals_and_events_between()
    {
        var approvals = new ApprovalStore(temp.Db);
        approvals.Add(new ApprovalRecord("2", ApprovalAction.BillVoid, "simran", "sup", "S1", null, null, 10m, null, Day.AddHours(5)));
        approvals.Add(new ApprovalRecord("1", ApprovalAction.LineVoid, "simran", "sup", "S1", null, "MILK", 5m, null, Day.AddHours(4)));
        approvals.Add(new ApprovalRecord("3", ApprovalAction.LineVoid, "simran", "sup", "S1", null, "MILK", 5m, null, Day.AddDays(1)));
        var shifts = new ShiftStore(temp.Db);
        shifts.LogEvent(new ShiftEvent("S1", ShiftEventKind.Hold, "simran", Day.AddHours(6)));
        shifts.LogEvent(new ShiftEvent("S1", ShiftEventKind.Recall, "simran", Day.AddHours(3)));
        shifts.LogEvent(new ShiftEvent("S1", ShiftEventKind.Hold, "simran", Day.AddDays(1)));

        Assert.Equal(["1", "2"], approvals.Between(Day, Day.AddDays(1)).Select(a => a.Id));
        var events = shifts.EventsBetween(Day, Day.AddDays(1));
        Assert.Equal([ShiftEventKind.Recall, ShiftEventKind.Hold], events.Select(e => e.Kind));
    }

    [Fact]
    public void Migration_adds_the_indexes_and_keeps_all_data()
    {
        new ReceiptStore(temp.Db).Save(Bill("A", Day));
        new ApprovalStore(temp.Db).Add(new ApprovalRecord("1", ApprovalAction.LineVoid, "simran", "sup", "S1", null, "MILK", 5m, null, Day));
        var shifts = new ShiftStore(temp.Db);
        shifts.Open(new ShiftOpening("S1", "c", "", Day, [new ReceiptPayment("Cash", 1m)]));
        new DeliveryStore(temp.Db, new ReceiptStore(temp.Db)).Add(Delivery("D1", DeliveryStatus.Open, Day));
        using (var c = temp.Db.Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = $"DROP INDEX ix_receipt_created; DROP INDEX ix_approval_at; PRAGMA user_version = {TillDb.SchemaVersion - 1}";
            cmd.ExecuteNonQuery();
        }

        temp.Db.Migrate();

        using var c2 = temp.Db.Open();
        using var q = c2.CreateCommand();
        q.CommandText = "SELECT name FROM sqlite_master WHERE type = 'index' AND name IN ('ix_receipt_created', 'ix_approval_at') ORDER BY name";
        using (var r = q.ExecuteReader())
        {
            Assert.True(r.Read()); Assert.Equal("ix_approval_at", r.GetString(0));
            Assert.True(r.Read()); Assert.Equal("ix_receipt_created", r.GetString(0));
            Assert.False(r.Read());
        }
        Assert.Equal(["A"], new ReceiptStore(temp.Db).Between(Day.AddHours(-1), Day.AddHours(1)).Select(x => x.ClientId));
        Assert.Single(new ApprovalStore(temp.Db).Between(Day.AddHours(-1), Day.AddHours(1)));
        Assert.NotNull(shifts.Get("S1"));
        Assert.Single(new DeliveryStore(temp.Db, new ReceiptStore(temp.Db)).Open());
    }
}
