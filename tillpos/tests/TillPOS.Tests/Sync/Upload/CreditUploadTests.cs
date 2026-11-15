using System.Text.Json;
using TillPOS.Core.Sales;
using TillPOS.Core.Shifts;
using TillPOS.Data;
using TillPOS.Sync.Customers;
using TillPOS.Sync.Upload;
using TillPOS.Tests.Data;
using TillPOS.Tests.Fakes;
using static TillPOS.Tests.TestUtil;

namespace TillPOS.Tests.Sync.Upload;

/// <summary>Credit sales go to ERPNext as unpaid Sales Invoices on the customer's account, exactly once, and stay out of the POS
/// Closing Shift.</summary>
public sealed class CreditUploadTests : IDisposable
{
    private static readonly TimeSpan Uae = TimeSpan.FromHours(4);
    private static readonly DateTimeOffset Morning = new(2026, 11, 15, 8, 0, 0, Uae);
    private const string ShiftId = "TILL1-SHIFT-20261115080000";
    private readonly TempDb temp = new();
    private readonly ShiftStore shifts;
    private readonly ReceiptStore receipts;
    private readonly FakeErp erp = new();
    private decimal erpDifference;

    public CreditUploadTests()
    {
        shifts = new ShiftStore(temp.Db);
        receipts = new ReceiptStore(temp.Db);
        UploadTestData.ErpComputesTheTillsTotals(erp, receipts);
        var pos = erp.OnInsert;
        erp.OnInsert = (doctype, doc) =>
        {
            if (doctype != "Sales Invoice") return pos?.Invoke(doctype, doc);
            var r = receipts.Get(doc.GetProperty("posa_client_request_id").GetString()!)!;
            return new Dictionary<string, object?>
            {
                ["grand_total"] = r.GrandTotal + erpDifference, ["rounded_total"] = 0m, ["paid_amount"] = 0m, ["change_amount"] = 0m,
                ["outstanding_amount"] = r.Kind == ReceiptKind.Return ? 0m : r.GrandTotal,
            };
        };
        shifts.Open(new ShiftOpening(ShiftId, "cashier1", "Al Ain Counter 1", Morning, [new ReceiptPayment("Cash Counter 1", 200m)]));
    }

    public void Dispose() => temp.Dispose();

    private Uploader New() => new(erp, erp, UploadMode.Live, shifts, receipts, new ApprovalStore(temp.Db), _ => PayloadTests.Counter1, "TILL1",
        "till1@shop.local", () => Morning.AddHours(4), (_, _) => { });

    private Receipt Credit(string id, decimal total, ReceiptKind kind = ReceiptKind.Sale, string? against = null)
    {
        var qty = kind == ReceiptKind.Return ? -1m : 1m;
        var r = new Receipt(id, kind, against, ShiftId, "cashier1", Morning.AddMinutes(30),
            [new ReceiptLine(1, "RICE5", "RICE 5KG", null, "Nos", 1m, qty, Math.Abs(total), Math.Abs(total), total, null, null, false, null)],
            total, Math.Round(total / 1.05m, 2), total - Math.Round(total / 1.05m, 2), total, false, 0m, 0m, [], 0m, 0m, kind == ReceiptKind.Return ? "sup" : null)
        {
            CashierUser = "cashier1@shop.local",
            Customer = "AL AIN HOTEL 4STAR",
            CustomerName = "AL AIN HOTEL 4STAR",
            IsCredit = true,
            Warehouse = "Stores - AAML",
        };
        receipts.Save(r);
        return r;
    }

    private List<JsonElement> Inserted(string doctype) => erp.Inserted.Where(i => i.Doctype == doctype).Select(i => i.Doc).ToList();

    [Fact]
    public async Task A_credit_sale_becomes_an_unpaid_sales_invoice_for_the_customer()
    {
        Credit("TILL1-20261115083000-000001", M("261.61"));

        await New().RunOnceAsync();

        var si = Assert.Single(Inserted("Sales Invoice"));
        Assert.Empty(Inserted("POS Invoice"));
        Assert.Equal(0, si.GetProperty("is_pos").GetInt32());
        Assert.Equal(1, si.GetProperty("update_stock").GetInt32());
        Assert.Equal("AL AIN HOTEL 4STAR", si.GetProperty("customer").GetString());
        Assert.Equal("2026-12-15", si.GetProperty("due_date").GetString());
        Assert.Equal("Stores - AAML", si.GetProperty("set_warehouse").GetString());
        Assert.Equal(1, si.GetProperty("disable_rounded_total").GetInt32());
        Assert.Equal("TILL1-20261115083000-000001", si.GetProperty("posa_client_request_id").GetString());
        Assert.False(si.TryGetProperty("payments", out _));
        Assert.False(si.TryGetProperty("posa_pos_opening_shift", out _));
        Assert.False(si.TryGetProperty("pos_profile", out _));
        Assert.Single(erp.Submitted, s => s.Doctype == "Sales Invoice");
        Assert.Equal(ReceiptSyncStatus.Synced, receipts.SyncInfo("TILL1-20261115083000-000001")!.Status);   // unpaid is expected
    }

    [Fact]
    public async Task A_credit_sale_already_in_erpnext_is_not_sent_twice()
    {
        Credit("TILL1-20261115083000-000001", M("50.00"));
        await New().RunOnceAsync();
        receipts.Retry("TILL1-20261115083000-000001");

        await New().RunOnceAsync();

        Assert.Single(Inserted("Sales Invoice"));
    }

    [Fact]
    public async Task A_total_ERPNext_changed_is_still_refused()
    {
        Credit("TILL1-20261115083000-000001", M("50.00"));
        erpDifference = 5m;

        await New().RunOnceAsync();

        Assert.Equal(ReceiptSyncStatus.Failed, receipts.SyncInfo("TILL1-20261115083000-000001")!.Status);
        Assert.DoesNotContain(erp.Submitted, s => s.Doctype == "Sales Invoice");
    }

    [Fact]
    public async Task Returning_a_credit_sale_is_a_credit_note_against_its_invoice()
    {
        Credit("TILL1-20261115083000-000001", M("50.00"));
        await New().RunOnceAsync();
        var original = receipts.SyncInfo("TILL1-20261115083000-000001")!.ErpName!;
        Credit("TILL1-20261115090000-000002", M("-50.00"), ReceiptKind.Return, "TILL1-20261115083000-000001");

        await New().RunOnceAsync();

        var ret = Inserted("Sales Invoice")[1];
        Assert.Equal(1, ret.GetProperty("is_return").GetInt32());
        Assert.Equal(original, ret.GetProperty("return_against").GetString());
        Assert.Equal(0, ret.GetProperty("update_outstanding_for_self").GetInt32());
        Assert.Equal(ReceiptSyncStatus.Synced, receipts.SyncInfo("TILL1-20261115090000-000002")!.Status);
    }

    [Fact]
    public async Task The_pos_closing_shift_leaves_credit_sales_out()
    {
        receipts.Save(UploadTestData.Sale("TILL1-20261115081000-000001", ShiftId, Morning.AddMinutes(10)));
        Credit("TILL1-20261115083000-000002", M("261.61"));
        shifts.Close(new ShiftClosing(ShiftId, Morning.AddHours(3), [new ShiftModeSummary("Cash Counter 1", 200m, 200m, 200m, 0m)], 1, 0,
            M("10.500"), M("10.000"), M("0.500")));

        await New().RunOnceAsync();

        var closing = Assert.Single(Inserted("POS Closing Shift"));
        var listed = closing.GetProperty("pos_transactions").EnumerateArray().Select(t => t.GetProperty("pos_invoice").GetString()).ToList();
        Assert.Single(listed);
        Assert.Equal(receipts.SyncInfo("TILL1-20261115081000-000001")!.ErpName, listed[0]);
    }

    [Fact]
    public void Not_yet_uploaded_credit_counts_toward_what_the_customer_owes()
    {
        Credit("TILL1-20261115083000-000001", M("100.00"));
        Credit("TILL1-20261115083000-000002", M("50.00"));
        receipts.MarkSynced("TILL1-20261115083000-000002", "ACC-SINV-1");

        Assert.Equal(M("100.00"), receipts.UnsyncedCreditTotal("AL AIN HOTEL 4STAR"));
        Assert.Equal(0m, receipts.UnsyncedCreditTotal("Mr. ESSA"));
    }

    // ---- Credit limit ----

    private void Customer(decimal? limit, bool bypass = false, string company = "Al Ain Market")
    {
        var rows = limit is null ? new List<object>() : [new Dictionary<string, object?> { ["company"] = company, ["credit_limit"] = limit, ["bypass_credit_limit_check"] = bypass ? 1 : 0 }];
        erp.Docs[("Customer", "AL AIN HOTEL 4STAR")] = new Dictionary<string, object?> { ["name"] = "AL AIN HOTEL 4STAR", ["credit_limits"] = rows };
    }

    private void Unpaid(decimal outstanding, string name) => erp.AddRow("Sales Invoice", new()
    {
        ["name"] = name, ["customer"] = "AL AIN HOTEL 4STAR", ["company"] = "Al Ain Market", ["docstatus"] = 1, ["outstanding_amount"] = outstanding,
    });

    [Fact]
    public async Task Without_a_credit_limit_any_amount_is_allowed()
    {
        Customer(null);

        var d = await new CustomerCreditChecker(erp).CheckAsync("AL AIN HOTEL 4STAR", "Al Ain Market", 99999m, 0m);

        Assert.True(d.Allowed);
        Assert.Null(d.Limit);
    }

    [Fact]
    public async Task Over_the_limit_is_refused_and_under_it_is_allowed()
    {
        Customer(1000m);
        Unpaid(600m, "ACC-SINV-1");
        Unpaid(200m, "ACC-SINV-2");
        var check = new CustomerCreditChecker(erp);

        var ok = await check.CheckAsync("AL AIN HOTEL 4STAR", "Al Ain Market", 150m, 0m);
        Assert.True(ok.Allowed);
        Assert.Equal(800m, ok.Outstanding);

        var over = await check.CheckAsync("AL AIN HOTEL 4STAR", "Al Ain Market", 150m, 100m);   // 100 more not uploaded yet
        Assert.False(over.Allowed);
        Assert.Equal(900m, over.Outstanding);
        Assert.Contains("1000.00", over.Message);
    }

    [Fact]
    public async Task A_limit_for_another_company_does_not_apply_and_a_bypassed_one_allows()
    {
        Customer(10m, company: "Other Company");
        Assert.True((await new CustomerCreditChecker(erp).CheckAsync("AL AIN HOTEL 4STAR", "Al Ain Market", 500m, 0m)).Allowed);

        Customer(10m, bypass: true);
        Unpaid(600m, "ACC-SINV-1");
        Assert.True((await new CustomerCreditChecker(erp).CheckAsync("AL AIN HOTEL 4STAR", "Al Ain Market", 500m, 0m)).Allowed);
    }
}
