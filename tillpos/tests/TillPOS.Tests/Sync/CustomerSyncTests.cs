using TillPOS.Data;
using TillPOS.Erp;
using TillPOS.Sync;
using TillPOS.Sync.Customers;
using TillPOS.Sync.Feeds;
using TillPOS.Tests.Data;
using TillPOS.Tests.Fakes;

namespace TillPOS.Tests.Sync;

public sealed class CustomerSyncTests : IDisposable
{
    private readonly TempDb temp = new();
    private readonly FakeErp erp = new();
    private readonly CustomerStore customers;
    private DateTimeOffset now = new(2026, 11, 15, 9, 0, 0, TimeSpan.FromHours(4));

    public CustomerSyncTests() => customers = new CustomerStore(temp.Db);

    public void Dispose() => temp.Dispose();

    private CustomerFeed Feed(SyncContext? ctx = null) =>
        new(ctx ?? new SyncContext(erp, new CatalogStore(temp.Db), new KeysetPager(erp, new InMemorySyncState()), "Al Ain Counter 1"), customers, () => now);

    private void Customer(string name, string modified, string? mobile = null, int disabled = 0, string? member = null) =>
        erp.AddRow("Customer", new()
        {
            ["name"] = name, ["customer_name"] = name, ["mobile_no"] = mobile, ["customer_group"] = "Commercial",
            ["disabled"] = disabled, ["loyalty_member_no"] = member, ["modified"] = modified,
        });

    [Fact]
    public async Task Every_enabled_customer_is_downloaded_and_a_disabled_one_is_not()
    {
        Customer("AL AIN HOTEL 4STAR", "2026-09-07 10:16:09");
        Customer("Mr. ESSA", "2026-09-07 10:14:45", "+971501234567", member: "AAM00124581");
        Customer("Old Customer", "2026-09-01 08:00:00", disabled: 1);

        await Feed().RunAsync(CancellationToken.None);

        Assert.Equal(["AL AIN HOTEL 4STAR", "Mr. ESSA"], customers.Search("").Select(c => c.Id));
        Assert.Equal("AAM00124581", customers.Find("Mr. ESSA")!.MemberNo);
        Assert.Equal("+971501234567", customers.Find("Mr. ESSA")!.Mobile);
    }

    [Fact]
    public async Task A_customer_disabled_later_is_removed_from_the_till()
    {
        var feed = Feed();
        Customer("Mr. ESSA", "2026-09-07 10:14:45");
        await feed.RunAsync(CancellationToken.None);

        erp.AddRow("Customer", new() { ["name"] = "Mr. ESSA", ["customer_name"] = "Mr. ESSA", ["disabled"] = 1, ["modified"] = "2026-11-15 08:00:00" });
        await feed.RunAsync(CancellationToken.None);

        Assert.Null(customers.Find("Mr. ESSA"));
    }

    [Fact]
    public async Task Without_the_loyalty_add_on_the_list_still_downloads_and_the_field_is_tried_again_an_hour_later()
    {
        Customer("AL AIN HOTEL 4STAR", "2026-09-07 10:16:09");
        erp.Fail = q => q.Doctype == "Customer" && q.Fields.Contains(CustomerFeed.MemberField)
            ? new ErpException(417, "Field not permitted in query: loyalty_member_no", "DataError") : null;
        var feed = Feed();

        await feed.RunAsync(CancellationToken.None);
        Assert.NotNull(customers.Find("AL AIN HOTEL 4STAR"));
        Assert.Contains("member numbers", feed.LastNote);

        var asks = erp.ListCalls.Count(q => q.Fields.Contains(CustomerFeed.MemberField));
        now = now.AddMinutes(30);
        await feed.RunAsync(CancellationToken.None);
        Assert.Equal(asks, erp.ListCalls.Count(q => q.Fields.Contains(CustomerFeed.MemberField)));

        now = now.AddMinutes(31);
        erp.Fail = null;
        await feed.RunAsync(CancellationToken.None);
        Assert.Null(feed.LastNote);
    }

    [Fact]
    public async Task Other_errors_are_not_hidden()
    {
        erp.Fail = _ => new ErpException(500, "Server down", null);

        await Assert.ThrowsAsync<ErpException>(() => Feed().RunAsync(CancellationToken.None));
    }

    [Fact]
    public async Task History_counts_till_bills_and_erpnext_invoices_and_their_credit()
    {
        void Si(string name, string date, decimal total, decimal outstanding, int consolidated = 0, string customer = "AL AIN HOTEL 4STAR") =>
            erp.AddRow("Sales Invoice", new()
            {
                ["name"] = name, ["customer"] = customer, ["posting_date"] = date, ["grand_total"] = total, ["outstanding_amount"] = outstanding,
                ["is_return"] = 0, ["docstatus"] = 1, ["is_consolidated"] = consolidated,
            });
        Si("ACC-SINV-1", "2026-11-14", 300m, 300m);
        Si("ACC-SINV-2", "2026-11-15", 200.004m, 0m);
        Si("ACC-SINV-CONS", "2026-11-15", 9999m, 0m, consolidated: 1);   // only sums up POS Invoices
        Si("ACC-SINV-OTHER", "2026-11-15", 50m, 50m, customer: "Mr. ESSA");
        erp.AddRow("POS Invoice", new()
        {
            ["name"] = "ACC-PSINV-9", ["customer"] = "AL AIN HOTEL 4STAR", ["posting_date"] = "2026-11-13", ["grand_total"] = 45.5m,
            ["outstanding_amount"] = 0m, ["is_return"] = 0, ["docstatus"] = 1,
        });

        var h = await new CustomerHistoryReader(erp).ReadAsync("AL AIN HOTEL 4STAR");

        Assert.Equal(3, h.Bills);
        Assert.Equal(545.50m, h.Total);
        Assert.Equal(300m, h.Unpaid);
        Assert.Equal(245.50m, h.Paid);
        Assert.Equal(new DateOnly(2026, 11, 15), h.LastPurchase);
        Assert.Equal(["ACC-SINV-2", "ACC-SINV-1", "ACC-PSINV-9"], h.Recent.Select(b => b.Number));
        Assert.False(h.FromThisTillOnly);
    }

    [Fact]
    public void A_refused_read_says_why_in_plain_words()
    {
        Assert.Contains("may not read invoices", CustomerHistoryReader.Why(new ErpException(403, "Not permitted", "PermissionError")));
        Assert.Contains("could not be reached", CustomerHistoryReader.Why(new HttpRequestException("no route")));
    }
}
