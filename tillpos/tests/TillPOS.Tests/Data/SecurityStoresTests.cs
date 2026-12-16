using TillPOS.Core.Security;
using TillPOS.Data;

namespace TillPOS.Tests.Data;

public sealed class SecurityStoresTests : IDisposable
{
    private readonly TempDb temp = new();

    public void Dispose() => temp.Dispose();

    [Fact]
    public void Cashier_list_is_replaced_as_a_whole()
    {
        var store = new CashierStore(temp.Db);
        store.ReplaceAll([new Cashier("a", "Ana", "a@x", "h1", false, true), new Cashier("b", "Ben", null, "h2", true, true)]);
        store.ReplaceAll([new Cashier("b", "Ben", null, "h2", true, false)]);

        var b = Assert.Single(store.All());
        Assert.Equal("b", b.Id);
        Assert.False(b.Enabled);
    }

    [Fact]
    public void Approvals_are_logged_until_uploaded()
    {
        var store = new ApprovalStore(temp.Db);
        var at = new DateTimeOffset(2026, 10, 6, 16, 0, 0, TimeSpan.FromHours(4));
        store.Add(new ApprovalRecord("1", ApprovalAction.LineVoid, "simran", "sup", "TILL2-SHIFT-20261006080000", "TILL2-1", "MILK", 6.79m, null, at));
        store.Add(new ApprovalRecord("2", ApprovalAction.NoSaleDrawerOpen, "simran", "sup", "TILL2-SHIFT-20261006080000", null, null, 0m, "change for customer", at.AddMinutes(1)));

        Assert.Equal(new[] { "1", "2" }, store.Unsynced().Select(a => a.Id));
        Assert.Equal(ApprovalAction.LineVoid, store.Unsynced()[0].Action);
        Assert.Equal("simran", store.Unsynced()[0].CashierId);
        Assert.Equal("TILL2-SHIFT-20261006080000", store.Unsynced()[0].ShiftClientId);

        store.MarkUploaded("1", "TPA-0001");
        Assert.Equal("2", Assert.Single(store.Unsynced()).Id);
    }

    [Fact]
    public void Approvals_are_read_back_per_shift()
    {
        var store = new ApprovalStore(temp.Db);
        var at = new DateTimeOffset(2026, 10, 6, 16, 0, 0, TimeSpan.FromHours(4));
        store.Add(new ApprovalRecord("1", ApprovalAction.LineVoid, "simran", "sup", "S1", null, "MILK", 6.79m, null, at));
        store.Add(new ApprovalRecord("2", ApprovalAction.BillVoid, "simran", "sup", "S2", null, null, 10m, null, at));
        store.Add(new ApprovalRecord("3", ApprovalAction.NoSaleDrawerOpen, "simran", "sup", "S1", null, null, 0m, null, at.AddMinutes(1)));

        Assert.Equal(["1", "3"], store.ByShift("S1").Select(a => a.Id));
    }

    [Fact]
    public void Reports_only_is_kept_and_is_off_for_cashiers_stored_before_it_existed()
    {
        var store = new CashierStore(temp.Db);
        store.ReplaceAll([new Cashier("r", "Reports", null, "h1", false, true) { ReportsOnly = true }]);
        Assert.True(Assert.Single(store.All()).ReportsOnly);

        using (var c = temp.Db.Open())
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = """UPDATE cashier SET json = '{"Id":"a","Name":"Ana","User":null,"PinHash":"h","IsSupervisor":true,"Enabled":true}'""";
            cmd.ExecuteNonQuery();
        }
        var old = Assert.Single(store.All());
        Assert.False(old.ReportsOnly);
        Assert.True(old.IsSupervisor);
    }
}
