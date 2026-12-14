using TillPOS.Core.Reports;
using TillPOS.Core.Sales;
using TillPOS.Sync.Reports;
using TillPOS.Tests.Fakes;

namespace TillPOS.Tests.Sync;

/// <summary>The read-only ERPNext match: the till's bills against what ERPNext holds for this till, day by day.</summary>
public class ErpMatchTests
{
    private const string Till = "TILL1";
    private static readonly TimeSpan Uae = TimeSpan.FromHours(4);
    private static readonly DateOnly Day1 = new(2026, 11, 15);
    private static readonly DateOnly Day2 = new(2026, 11, 16);

    private static Receipt Bill(string id, decimal grand, int day = 15, decimal change = 0m) =>
        new($"{Till}-{id}", ReceiptKind.Sale, null, "S1", "sajjad", new DateTimeOffset(2026, 11, day, 10, 0, 0, Uae), [],
            grand, grand, 0m, grand, false, 0m, 0m, [new ReceiptPayment("Cash", grand + change)], change, 0m, null);

    private static ErpBill Erp(string id, decimal grand, int day = 15, string doctype = "POS Invoice", int docstatus = 1,
        string status = "Consolidated", decimal change = 0m, bool isReturn = false) =>
        new($"{Till}-{id}", doctype, new DateOnly(2026, 11, day), docstatus, grand, status, isReturn, change);

    [Fact]
    public void Matching_bills_give_no_difference()
    {
        var rows = ErpMatch.Compare([Bill("a", 10m), Bill("b", 5.5m)], [Erp("a", 10m), Erp("b", 5.5m)]);

        var row = Assert.Single(rows);
        Assert.Equal(Day1, row.Day);
        Assert.Equal((2, 15.5m, 2, 15.5m), (row.TillBills, row.TillTotal, row.ErpBills, row.ErpTotal));
        Assert.Equal(0m, row.Difference);
        Assert.Equal((0, 0, 0, 0, 0), (row.NotInErp, row.NotConsolidated, row.LostChange, row.ErpOnly, row.CancelledInErp));
    }

    [Fact]
    public void A_bill_not_in_ErpNext_is_counted_for_its_day()
    {
        var rows = ErpMatch.Compare([Bill("a", 10m), Bill("b", 4m, day: 16)], [Erp("a", 10m)]);

        Assert.Equal([Day1, Day2], rows.Select(r => r.Day));
        Assert.Equal(0, rows[0].NotInErp);
        Assert.Equal(1, rows[1].NotInErp);
        Assert.Equal(-4m, rows[1].Difference);
    }

    [Fact]
    public void A_paid_POS_invoice_is_not_consolidated_but_a_consolidated_one_is_fine()
    {
        var rows = ErpMatch.Compare([Bill("a", 10m), Bill("b", 5m), Bill("c", 7m)],
            [Erp("a", 10m, status: "Paid"), Erp("b", 5m, status: "Consolidated"), Erp("c", 7m, doctype: "Sales Invoice", status: "Paid")]);

        Assert.Equal(1, Assert.Single(rows).NotConsolidated);
    }

    [Fact]
    public void Split_bill_with_change_zero_in_erp_is_lost_change()
    {
        var rows = ErpMatch.Compare([Bill("a", 10m, change: 2m), Bill("b", 10m, change: 2m), Bill("c", 10m)],
            [Erp("a", 10m, change: 0m), Erp("b", 10m, change: 2m), Erp("c", 10m, change: 0m)]);

        Assert.Equal(1, Assert.Single(rows).LostChange);
    }

    [Fact]
    public void Erp_bill_unknown_to_the_till_is_flagged()
    {
        var rows = ErpMatch.Compare([Bill("a", 10m)], [Erp("a", 10m), Erp("zzz", 3m, day: 16)]);

        Assert.Equal(0, rows[0].ErpOnly);
        Assert.Equal(1, rows[1].ErpOnly);
        Assert.Equal((0, 0m, 1, 3m), (rows[1].TillBills, rows[1].TillTotal, rows[1].ErpBills, rows[1].ErpTotal));
        Assert.Equal(3m, rows[1].Difference);
    }

    [Fact]
    public void Cancelled_only_copy_is_flagged_and_not_counted()
    {
        var rows = ErpMatch.Compare([Bill("a", 10m), Bill("b", 5m)],
            [Erp("a", 10m, docstatus: 2), Erp("b", 5m), Erp("b", 5m, docstatus: 2), Erp("x", 9m, docstatus: 2)]);

        var row = Assert.Single(rows);
        Assert.Equal(1, row.CancelledInErp);
        Assert.Equal(0, row.NotInErp);
        Assert.Equal((1, 5m, 0), (row.ErpBills, row.ErpTotal, row.ErpOnly));
        Assert.Equal(-10m, row.Difference);
    }

    [Fact]
    public void Returns_net_into_the_day_and_are_never_not_consolidated()
    {
        Receipt Return(string id, decimal grand) => Bill(id, grand) with { Kind = ReceiptKind.Return };
        var rows = ErpMatch.Compare([Bill("a", 10m), Return("r1", -4m), Return("r2", -3m)],
            [Erp("a", 10m), Erp("r1", -4m, status: "Return", isReturn: true), Erp("r2", -3m, status: "Paid", isReturn: true)]);

        var row = Assert.Single(rows);
        Assert.Equal((3, 3m, 3, 3m, 0m), (row.TillBills, row.TillTotal, row.ErpBills, row.ErpTotal, row.Difference));
        Assert.Equal(0, row.NotConsolidated);
        Assert.Equal(0, row.ErpOnly);
    }

    [Fact]
    public void Bills_are_placed_on_their_shop_time_day()
    {
        Receipt At(string id, DateTimeOffset when) => Bill(id, 10m) with { CreatedAt = when };
        var early = new DateTimeOffset(2026, 11, 16, 1, 0, 0, Uae);   // 21:00 UTC on the 15th
        var late = new DateTimeOffset(2026, 11, 15, 23, 30, 0, Uae);  // 19:30 UTC on the 15th
        var rows = ErpMatch.Compare([At("e", early), At("l", late)], [Erp("e", 10m, day: 16), Erp("l", 10m, day: 15)]);

        Assert.Equal([Day1, Day2], rows.Select(r => r.Day));
        Assert.All(rows, r => Assert.Equal((1, 1, 0m), (r.TillBills, r.ErpBills, r.Difference)));
    }

    [Fact]
    public void A_copy_posted_on_another_day_shows_on_both_days_without_a_flag()
    {
        var rows = ErpMatch.Compare([Bill("a", 10m)], [Erp("a", 10m, day: 16)]);

        Assert.Equal(-10m, rows[0].Difference);
        Assert.Equal(10m, rows[1].Difference);
        Assert.All(rows, r => Assert.Equal((0, 0, 0), (r.NotInErp, r.ErpOnly, r.CancelledInErp)));
    }

    [Fact]
    public void Each_day_shows_the_tills_cash_rounding_on_its_own()
    {
        Receipt Rounded(string id, decimal grand, decimal rounding, int day = 15) => Bill(id, grand, day) with { RoundingDifference = rounding };
        var rows = ErpMatch.Compare([Rounded("a", 10.1m, -0.1m), Rounded("b", 5.12m, 0.13m), Rounded("c", 3m, 0.05m, day: 16)],
            [Erp("a", 10.1m), Erp("b", 5.12m), Erp("c", 3m, day: 16)]);

        Assert.Equal([0.03m, 0.05m], rows.Select(r => r.TillRounding));
        Assert.All(rows, r => Assert.Equal(0m, r.Difference));       // totals stay before rounding
    }

    [Fact]
    public async Task Reader_refuses_more_than_62_days()
    {
        var erp = new FakeErp();
        PosRows(erp, 3);

        await Assert.ThrowsAsync<ArgumentException>(() => new ErpMatchReader(erp).ReadAsync(Till, Day1, Day1.AddDays(62), CancellationToken.None));
        Assert.Empty(erp.ListCalls);
        await new ErpMatchReader(erp).ReadAsync(Till, Day1, Day1.AddDays(61), CancellationToken.None);   // 62 days, both included
        Assert.NotEmpty(erp.ListCalls);
    }

    private static void PosRows(FakeErp erp, int count, string till = Till)
    {
        for (var i = 0; i < count; i++)
            erp.AddRow("POS Invoice", new()
            {
                ["name"] = $"POS-{i:00000}", ["posa_client_request_id"] = $"{till}-{i}", ["posting_date"] = "2026-11-15",
                ["docstatus"] = 1, ["grand_total"] = 1.5m, ["status"] = "Consolidated", ["is_return"] = 0, ["change_amount"] = 0m,
            });
    }

    [Fact]
    public async Task Reader_pages_and_reads_both_doctypes()
    {
        var erp = new FakeErp();
        PosRows(erp, 600);
        PosRows(erp, 3, "OTHER");
        for (var i = 0; i < 2; i++)
            erp.AddRow("Sales Invoice", new()
            {
                ["name"] = $"SINV-{i}", ["posa_client_request_id"] = $"{Till}-s{i}", ["posting_date"] = "2026-11-16",
                ["docstatus"] = 2, ["grand_total"] = "4.25", ["status"] = "Cancelled", ["is_return"] = 1, ["change_amount"] = 0m,
            });
        erp.AddRow("Sales Invoice", new()
        {
            ["name"] = "SINV-draft", ["posa_client_request_id"] = $"{Till}-d", ["posting_date"] = "2026-11-16", ["docstatus"] = 0,
        });
        erp.AddRow("Sales Invoice", new()
        {
            ["name"] = "SINV-late", ["posa_client_request_id"] = $"{Till}-l", ["posting_date"] = "2026-12-01", ["docstatus"] = 1,
        });

        var bills = await new ErpMatchReader(erp).ReadAsync(Till, Day1, Day2, CancellationToken.None);

        Assert.Equal(602, bills.Count);
        Assert.Equal(600, bills.Count(b => b.Doctype == "POS Invoice"));
        var cancelledReturn = bills.First(b => b.Doctype == "Sales Invoice");
        Assert.Equal((2, 4.25m, true, Day2, "Cancelled"), (cancelledReturn.DocStatus, cancelledReturn.GrandTotal, cancelledReturn.IsReturn,
            cancelledReturn.PostingDate, cancelledReturn.Status));

        Assert.All(erp.ListCalls, q => Assert.Equal("name asc", q.OrderBy));
        // Keyset paging: every page starts at 0 and asks for names after the last one read, so a page never skips or repeats
        // rows as ERPNext grows, and no offset is scanned.
        var posCalls = erp.ListCalls.Where(q => q.Doctype == "POS Invoice").ToList();
        Assert.Equal([0, 0], posCalls.Select(q => q.Start));
        Assert.DoesNotContain(posCalls[0].Filters, f => (string)f[0] == "name");
        Assert.Contains(posCalls[1].Filters, f => (string)f[0] == "name" && (string)f[1] == ">" && (string)f[2] == "POS-00499");
        var filters = erp.ListCalls[0].Filters;
        Assert.Contains(filters, f => (string)f[0] == "posa_client_request_id" && (string)f[1] == "like" && (string)f[2] == "TILL1-%");
        Assert.Contains(filters, f => (string)f[0] == "posting_date" && (string)f[1] == "between");
        Assert.Contains(filters, f => (string)f[0] == "docstatus" && (string)f[1] == "in");
    }

    [Fact]
    public async Task Reader_never_writes()
    {
        var erp = new FakeErp();
        PosRows(erp, 3);

        await new ErpMatchReader(erp).ReadAsync(Till, Day1, Day2, CancellationToken.None);

        Assert.Empty(erp.Inserted);
        Assert.Empty(erp.Submitted);
        Assert.Empty(erp.Updated);
        Assert.Empty(erp.Calls);
    }
}
