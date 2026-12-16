using TillPOS.Core.Security;
using TillPOS.Data;
using TillPOS.Erp;
using TillPOS.Sync;
using TillPOS.Sync.Feeds;
using TillPOS.Tests.Data;
using TillPOS.Tests.Fakes;

namespace TillPOS.Tests.Sync;

public sealed class CashierFeedTests : IDisposable
{
    private readonly TempDb temp = new();
    private readonly FakeErp erp = new();
    private readonly CashierStore cashiers;
    private readonly CashierFeed feed;

    public CashierFeedTests()
    {
        cashiers = new CashierStore(temp.Db);
        var store = new CatalogStore(temp.Db);
        feed = new CashierFeed(new SyncContext(erp, store, new KeysetPager(erp, new InMemorySyncState()), "Test Counter"), cashiers);
    }

    public void Dispose() => temp.Dispose();

    private void Row(string id, string? pin, bool supervisor = false, bool enabled = true) => erp.AddRow("POS Cashier", new()
    {
        ["name"] = id, ["cashier_name"] = id.ToUpperInvariant(), ["user"] = $"{id}@quickgroc.com", ["pin"] = pin,
        ["is_supervisor"] = supervisor ? 1 : 0, ["enabled"] = enabled ? 1 : 0,
    });

    [Fact]
    public async Task Downloads_cashiers_with_hashed_pins()
    {
        Row("simran", "1234");
        Row("sup", "987654", supervisor: true);

        Assert.Equal(2, await feed.RunAsync(default));

        var all = cashiers.All();
        Assert.All(all, c => Assert.DoesNotContain("1234", c.PinHash));
        var auth = new Authenticator(cashiers.All);
        Assert.Equal("simran", auth.Login("1234")!.Id);
        Assert.Equal("simran@quickgroc.com", auth.Login("1234")!.User);
        Assert.Equal("sup", auth.Supervisor("987654")!.Id);
    }

    [Fact]
    public async Task Cashiers_with_missing_or_invalid_pins_are_skipped()
    {
        Row("ok", "1234");
        Row("nopin", null);
        Row("short", "12");

        await feed.RunAsync(default);

        Assert.Equal("ok", Assert.Single(cashiers.All()).Id);
    }

    [Fact]
    public async Task Unchanged_pin_keeps_its_stored_hash()
    {
        Row("simran", "1234");
        await feed.RunAsync(default);
        var first = cashiers.All()[0].PinHash;

        await feed.RunAsync(default);

        Assert.Equal(first, cashiers.All()[0].PinHash);
    }

    [Fact]
    public async Task Missing_doctype_gives_a_clear_message_and_keeps_the_local_list()
    {
        cashiers.ReplaceAll([new Cashier("kept", "Kept", null, PinHasher.Hash("1234"), false, true)]);
        erp.Fail = q => q.Doctype == "POS Cashier" ? new ErpException(404, "DocType POS Cashier not found", "DoesNotExistError") : null;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => feed.RunAsync(default));

        Assert.Contains("POS Cashier", ex.Message);
        Assert.Equal("kept", Assert.Single(cashiers.All()).Id);
    }

    private void KeepLocal() => cashiers.ReplaceAll([new Cashier("kept", "Kept", null, PinHasher.Hash("1234"), false, true)]);

    [Fact]
    public async Task All_rows_invalid_while_a_local_list_exists_throws_and_keeps_the_list()
    {
        KeepLocal();
        Row("a", null);
        Row("b", "12");

        await Assert.ThrowsAsync<InvalidOperationException>(() => feed.RunAsync(default));

        Assert.Equal("kept", Assert.Single(cashiers.All()).Id);
    }

    [Fact]
    public async Task Empty_server_list_while_a_local_list_exists_throws_and_keeps_the_list()
    {
        KeepLocal();

        await Assert.ThrowsAsync<InvalidOperationException>(() => feed.RunAsync(default));

        Assert.Equal("kept", Assert.Single(cashiers.All()).Id);
    }

    [Fact]
    public async Task Empty_server_list_and_empty_local_list_is_fine() =>
        Assert.Equal(0, await feed.RunAsync(default));

    [Fact]
    public async Task Result_counts_stored_skipped_and_shared_pins()
    {
        Row("a", "1234");
        Row("b", "1234");
        Row("c", "5678");
        Row("d", null);

        Assert.Equal(3, await feed.RunAsync(default));

        Assert.Equal(new CashierFeedResult(3, 1, 1), feed.LastResult);
    }

    // ---- 1.7.3: the "Reports only" box, which ERPNext may not have yet ----

    private static ErpException FieldMissing() => new(417, "Field not permitted in query: custom_reports_only", "DataError");

    private void ReportsRow() => erp.AddRow("POS Cashier", new()
    {
        ["name"] = "reports", ["cashier_name"] = "Reports", ["user"] = null, ["pin"] = "7777", ["is_supervisor"] = 0, ["enabled"] = 1,
        ["custom_reports_only"] = 1,
    });

    [Fact]
    public async Task The_reports_only_box_is_downloaded()
    {
        Row("simran", "1234");
        ReportsRow();
        await feed.RunAsync(default);
        Assert.Equal(["reports"], cashiers.All().Where(c => c.ReportsOnly).Select(c => c.Id));
    }

    [Fact]
    public async Task Cashiers_still_download_when_erpnext_has_no_reports_only_box()
    {
        Row("simran", "1234");
        erp.Fail = q => q.Doctype == "POS Cashier" && q.Fields.Contains("custom_reports_only") ? FieldMissing() : null;

        Assert.Equal(1, await feed.RunAsync(default));
        Assert.False(Assert.Single(cashiers.All()).ReportsOnly);
    }

    [Fact]
    public async Task A_reports_pin_never_turns_into_a_cashier_when_the_box_disappears()
    {
        Row("simran", "1234");
        ReportsRow();
        await feed.RunAsync(default);
        erp.Fail = q => q.Doctype == "POS Cashier" && q.Fields.Contains("custom_reports_only") ? FieldMissing() : null;

        await feed.RunAsync(default);

        Assert.Equal(["reports"], cashiers.All().Where(c => c.ReportsOnly).Select(c => c.Id));
    }

    [Fact]
    public async Task Any_other_refusal_is_reported_and_keeps_the_local_list()
    {
        KeepLocal();
        erp.Fail = q => q.Doctype == "POS Cashier" ? new ErpException(403, "Not permitted", "PermissionError") : null;
        await Assert.ThrowsAsync<ErpException>(() => feed.RunAsync(default));
        Assert.Equal("kept", Assert.Single(cashiers.All()).Id);
    }
}
