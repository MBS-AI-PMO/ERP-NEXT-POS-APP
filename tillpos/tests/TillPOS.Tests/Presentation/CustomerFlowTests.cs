using TillPOS.Core.Catalog;
using TillPOS.Core.Customers;
using TillPOS.Core.Sales;
using TillPOS.Erp;
using TillPOS.Presentation;
using static TillPOS.Tests.TestUtil;

namespace TillPOS.Tests.Presentation;

/// <summary>Customers on the till: F1 search, the app's member card, the customer on the bill, and what they have bought.</summary>
public sealed class CustomerFlowTests : IDisposable
{
    private readonly PresentationFixture f = new();
    private static readonly TillCustomer Hotel = new("AL AIN HOTEL 4STAR", "AL AIN HOTEL 4STAR", Group: "Commercial");
    private static readonly TillCustomer Essa = new("Mr. ESSA", "Mr. ESSA", "+971501234567", "AAM00124581", "Individual");

    public CustomerFlowTests()
    {
        f.LogInWithOpenShift();
        f.Customers.Upsert([Hotel, Essa, new TillCustomer("Walk-In Customer", "Walk-In Customer")]);
        f.Ctx.Kv.SavePosSettings("Al Ain Counter 2", new PosSettings("Al Ain Counter 2", "AL AIN MARKETING L.L.C", "AL AIN MARKETING L.L.C", null, null,
            "AED", "Stores - AAML", "Standard Selling", "Walk-In Customer", null, null, false, 0.25m, 0.5m, []));
    }

    public void Dispose() => f.Dispose();

    private SaleViewModel Sale() => new(f.Ctx, f.Session, new SupervisorGate(f.Ctx, f.Session), (_, _) => "payment", () => "login");

    private CustomerViewModel Dialog() => new(f.Ctx, f.Session);

    [Fact]
    public void F1_puts_the_chosen_customer_on_the_bill()
    {
        var sale = Sale();
        f.Dialogs.OnCustomer = vm => { vm.SearchText = "hotel"; vm.Choose(); return vm.Chosen; };

        sale.CustomerCommand.Execute(null);

        Assert.Equal(Hotel, sale.Cart.Customer);
        Assert.True(sale.HasCustomer);
        Assert.Equal("AL AIN HOTEL 4STAR", sale.CustomerName);
    }

    [Fact]
    public void Closing_the_dialog_without_choosing_changes_nothing()
    {
        var sale = Sale();
        f.Dialogs.OnCustomer = _ => null;

        sale.CustomerCommand.Execute(null);

        Assert.Null(sale.Cart.Customer);
        Assert.False(sale.HasCustomer);
    }

    [Fact]
    public void Scanning_the_app_member_card_on_the_bill_attaches_the_customer_and_adds_no_item()
    {
        var sale = Sale();

        sale.Scan("AAM00124581");

        Assert.Equal(Essa, sale.Cart.Customer);
        Assert.Empty(sale.Cart.Lines);
        Assert.False(sale.MessageIsError);
    }

    [Fact]
    public void An_unknown_member_card_says_so()
    {
        var sale = Sale();

        sale.Scan("AAM99999999");

        Assert.Null(sale.Cart.Customer);
        Assert.True(sale.MessageIsError);
        Assert.Contains("AAM99999999", sale.Message);
    }

    [Fact]
    public void The_customer_can_be_taken_off_the_bill()
    {
        var sale = Sale();
        sale.Scan("AAM00124581");

        sale.DetachCustomerCommand.Execute(null);

        Assert.Null(sale.Cart.Customer);
        Assert.False(sale.HasCustomer);
    }

    [Fact]
    public void The_paid_bill_goes_to_erpnext_with_the_customer_and_prints_the_name()
    {
        var sale = Sale();
        sale.Scan("111");
        sale.Scan("AAM00124581");
        var plan = new TillPOS.Core.Payments.PaymentCalculator(sale.Money).Plan(sale.Cart.Totals().GrandTotal, TillPOS.Core.Payments.Tender.Card());

        var receipt = sale.Record(plan, PresentationFixture.Simran, f.Session.Shift!);

        Assert.Equal("Mr. ESSA", receipt.Customer);
        Assert.Equal("Mr. ESSA", receipt.CustomerName);
        Assert.Equal("Mr. ESSA", f.Ctx.Receipts.Get(receipt.ClientId)!.Customer);
        Assert.Null(sale.Cart.Customer);    // the next bill starts without a customer
        Assert.Contains("Customer  : Mr. ESSA", string.Join("\n", TillPOS.Printing.ReceiptRenderer.TextLines(receipt,
            new TillPOS.Printing.ReceiptHeader("AL AIN", null, null, "Till 2", null), TillPOS.Printing.PaperWidth.Mm80)));
    }

    [Fact]
    public void Hold_and_recall_keep_the_customer()
    {
        var sale = Sale();
        sale.Scan("111");
        sale.Scan("AAM00124581");
        sale.Hold();
        Assert.Null(sale.Cart.Customer);

        f.Dialogs.OnHeldBills = vm => vm.Bills[0].Id;
        sale.Recall();

        Assert.Equal(Essa, sale.Cart.Customer);
        Assert.Single(sale.Cart.Lines);
    }

    [Fact]
    public void A_crash_restore_keeps_the_customer()
    {
        var sale = Sale();
        sale.Scan("111");
        sale.Scan("AAM00124581");

        var restored = Sale();      // the till restarted

        Assert.Equal(Essa, restored.Cart.Customer);
        Assert.Single(restored.Cart.Lines);
    }

    [Fact]
    public void After_the_sale_a_restart_starts_without_the_customer()
    {
        var sale = Sale();
        sale.Scan("111");
        sale.Scan("AAM00124581");
        var plan = new TillPOS.Core.Payments.PaymentCalculator(sale.Money).Plan(sale.Cart.Totals().GrandTotal, TillPOS.Core.Payments.Tender.Card());
        sale.Record(plan, PresentationFixture.Simran, f.Session.Shift!);

        var restored = Sale();

        Assert.Null(restored.Cart.Customer);
        Assert.Empty(restored.Cart.Lines);
    }

    [Fact]
    public void The_dialog_lists_everyone_and_finds_by_phone_name_or_card()
    {
        var vm = Dialog();
        Assert.Equal(3, vm.Results.Count);

        vm.SearchText = "050 123 4567";
        Assert.Equal(Essa, Assert.Single(vm.Results));
        Assert.Equal(Essa, vm.Selected);

        vm.SearchText = "AAM00124581";
        Assert.Equal(Essa, vm.Selected);

        vm.SearchText = "nobody";
        Assert.Empty(vm.Results);
        Assert.Equal("No customer found.", vm.Message);
    }

    [Fact]
    public async Task Selecting_a_customer_shows_bills_paid_and_credit_from_erpnext()
    {
        f.CustomerHistory = (id, _) => Task.FromResult(CustomerHistory.Of([
            new CustomerBill("ACC-SINV-1", new DateOnly(2026, 11, 14), 300m, 300m, false),
            new CustomerBill("ACC-PSINV-2", new DateOnly(2026, 11, 15), 45.5m, 0m, false),
        ]));
        var vm = Dialog();

        vm.SearchText = "hotel 4star";
        await vm.HistoryLoaded;

        Assert.True(vm.HasHistory);
        Assert.Equal("2", vm.BillsText);
        Assert.Equal("345.50", vm.TotalText);
        Assert.Equal("45.50", vm.PaidText);
        Assert.Equal("300.00", vm.UnpaidText);
        Assert.Equal("15/11/2026", vm.LastPurchaseText);
        Assert.Equal(["Paid", "Credit 300.00"], vm.RecentBills.Select(b => b.Status));
        Assert.Contains("ERPNext", vm.HistoryNote);
    }

    [Fact]
    public async Task Offline_it_shows_this_tills_bills_and_says_so()
    {
        f.CustomerHistory = (_, _) => Task.FromException<CustomerHistory>(new HttpRequestException("no route"));
        f.Ctx.Receipts.Save(new Receipt("TILL2-20261007090000-000001", ReceiptKind.Sale, null, "TILL2-SHIFT-20261007080000", "simran",
            f.Clock.Now, [], M("12.50"), M("11.90"), M("0.60"), M("12.50"), false, 0m, 0m, [new ReceiptPayment("Cash Counter 2", M("12.50"))], 0m, 0m, null)
            { Customer = "Mr. ESSA", CustomerName = "Mr. ESSA" });
        var vm = Dialog();

        vm.SearchText = "essa";
        await vm.HistoryLoaded;

        Assert.Equal("1", vm.BillsText);
        Assert.Equal("12.50", vm.TotalText);
        Assert.Equal("0.00", vm.UnpaidText);
        Assert.Contains("this till's bills only", vm.HistoryNote);
    }

    [Fact]
    public async Task The_walk_in_customer_has_no_history_to_load()
    {
        var vm = Dialog();
        await vm.HistoryLoaded;
        var asked = false;
        f.CustomerHistory = (_, _) => { asked = true; return Task.FromResult(CustomerHistory.Of([])); };

        vm.SearchText = "walk-in";
        await vm.HistoryLoaded;

        Assert.False(asked);
        Assert.False(vm.HasHistory);
        Assert.Contains("default customer", vm.HistoryNote);
    }

    [Fact]
    public async Task A_refused_read_falls_back_and_explains()
    {
        f.CustomerHistory = (_, _) => Task.FromException<CustomerHistory>(new ErpException(403, "Not permitted", "PermissionError"));
        var vm = Dialog();

        vm.SearchText = "palace hotel 4star";
        vm.SearchText = "4star";
        await vm.HistoryLoaded;

        Assert.Contains("may not read invoices", vm.HistoryNote);
        Assert.Equal("0", vm.BillsText);
    }

    [Fact]
    public void The_payment_screen_names_the_customer()
    {
        var sale = Sale();
        sale.Scan("111");
        sale.Scan("AAM00124581");

        var pay = new PaymentViewModel(f.Ctx, f.Session, sale, TillPOS.Core.Payments.TenderKind.Cash);

        Assert.Equal("Mr. ESSA", pay.CustomerName);
    }
}
