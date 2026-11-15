using TillPOS.Core.Customers;
using TillPOS.Core.Payments;
using TillPOS.Core.Sales;
using TillPOS.Core.Security;
using TillPOS.Presentation;
using TillPOS.Sync.Customers;

namespace TillPOS.Tests.Presentation;

/// <summary>Credit on the payment screen: only with a customer, checked against the credit limit in ERPNext, approved by a
/// supervisor; nothing taken, no drawer. Its return goes back on the account.</summary>
public sealed class CreditPaymentTests : IDisposable
{
    private static readonly TillCustomer Hotel = new("AL AIN HOTEL 4STAR", "AL AIN HOTEL 4STAR", Group: "Commercial");
    private readonly PresentationFixture f = new();
    private readonly List<(string Customer, decimal Amount)> checks = [];
    private Func<CreditDecision> answer = () => new CreditDecision(true, null, 0m, "No credit limit for this customer.");
    private readonly TillContext ctx;
    private readonly SaleViewModel sale;

    public CreditPaymentTests()
    {
        f.LogInWithOpenShift();
        ctx = f.Ctx with
        {
            CreditCheck = (customer, amount, _) =>
            {
                checks.Add((customer, amount));
                return Task.FromResult(answer());
            },
        };
        sale = new SaleViewModel(ctx, f.Session, new SupervisorGate(ctx, f.Session), (s, kind) => new PaymentViewModel(ctx, f.Session, s, kind), () => "login");
        sale.Scan("111");
        sale.Scan("111");                                              // 13.58
    }

    public void Dispose() => f.Dispose();

    private PaymentViewModel Pay(TenderKind kind = TenderKind.Cash) => new(ctx, f.Session, sale, kind);

    private PaymentViewModel PayOnCredit()
    {
        sale.Cart.Attach(Hotel);
        var vm = Pay();
        vm.SetKindCommand.Execute("Credit");
        Assert.True(vm.IsCredit);
        return vm;
    }

    [Fact]
    public void Credit_is_offered_only_with_a_customer_on_the_bill()
    {
        var walkIn = Pay();
        Assert.False(walkIn.CanCredit);
        walkIn.SetKindCommand.Execute("Credit");
        Assert.Equal(TenderKind.Cash, walkIn.Kind);

        sale.Cart.Attach(Hotel);
        var vm = Pay();
        Assert.True(vm.CanCredit);
        vm.SetKindCommand.Execute("Credit");
        Assert.True(vm.IsCredit);
        Assert.False(vm.ShowsCashEntry);
        Assert.Equal("13.58", vm.AmountDue);                            // exact, never rounded
    }

    [Fact]
    public async Task An_approved_credit_sale_is_saved_on_the_customer_and_printed_without_the_drawer()
    {
        var vm = PayOnCredit();
        f.Dialogs.Pins.Enqueue("9999");

        vm.CompleteCommand.Execute(null);
        await vm.CreditCompletion!;

        Assert.Equal([("AL AIN HOTEL 4STAR", 13.58m)], checks);
        var receipt = Assert.Single(f.Ctx.Receipts.ListPending(10));
        Assert.True(receipt.IsCredit);
        Assert.Equal("AL AIN HOTEL 4STAR", receipt.Customer);
        Assert.Empty(receipt.Payments);
        var (printed, drawer, _) = Assert.Single(f.Output.Printed);
        Assert.Equal(receipt.ClientId, printed.ClientId);
        Assert.False(drawer);
        var approval = Assert.Single(f.Ctx.Approvals.Unsynced(), a => a.Action == ApprovalAction.CreditSale);
        Assert.Equal("sup", approval.SupervisorId);
        Assert.Equal(13.58m, approval.Amount);
        Assert.Contains("AL AIN HOTEL 4STAR", approval.Reason);
        Assert.Same(sale, f.Navigator.Current);
        Assert.StartsWith($"Saved {receipt.ClientId} on AL AIN HOTEL 4STAR's account", sale.Message);
    }

    [Fact]
    public async Task Over_the_credit_limit_is_refused_before_any_pin()
    {
        answer = () => new CreditDecision(false, 1000m, 990m, "Over the credit limit: the limit is 1000.00, the customer owes 990.00, and this bill is 13.58.");
        var vm = PayOnCredit();

        vm.CompleteCommand.Execute(null);
        await vm.CreditCompletion!;

        Assert.Empty(f.Ctx.Receipts.ListPending(10));
        Assert.Equal(0, f.Dialogs.PinRequests);
        Assert.StartsWith("Credit refused. Over the credit limit", vm.Message);
        Assert.Contains(f.Dialogs.Infos, i => i.Contains("1000.00"));
        Assert.True(vm.CompleteCommand.CanExecute(null));               // the cashier can still take cash or card
    }

    [Fact]
    public async Task Offline_credit_is_refused()
    {
        answer = () => throw new HttpRequestException("No route to host");
        var vm = PayOnCredit();

        vm.CompleteCommand.Execute(null);
        await vm.CreditCompletion!;

        Assert.Empty(f.Ctx.Receipts.ListPending(10));
        Assert.StartsWith("Cannot reach ERPNext", vm.Message);
    }

    [Fact]
    public async Task Without_the_supervisor_pin_nothing_is_saved()
    {
        var vm = PayOnCredit();                                         // no PIN queued: the dialog is closed

        vm.CompleteCommand.Execute(null);
        await vm.CreditCompletion!;

        Assert.Empty(f.Ctx.Receipts.ListPending(10));
        Assert.Empty(f.Output.Printed);
        Assert.Equal("The credit sale was not approved.", vm.Message);
    }

    [Fact]
    public async Task Returning_a_credit_sale_takes_it_off_the_account_without_the_drawer()
    {
        var pay = PayOnCredit();
        f.Dialogs.Pins.Enqueue("9999");
        pay.CompleteCommand.Execute(null);
        await pay.CreditCompletion!;
        var original = Assert.Single(f.Ctx.Receipts.ListPending(10));
        f.Output.Printed.Clear();

        sale.Return();
        var vm = Assert.IsType<ReturnViewModel>(f.Navigator.Current);
        vm.FindText = original.ClientId;
        vm.FindCommand.Execute(null);
        Assert.True(vm.OnCredit);
        Assert.Equal("TAKEN OFF THE CUSTOMER'S ACCOUNT (AED)", vm.RefundDueTitle);
        vm.Lines[0].IncrementCommand.Execute(null);
        vm.SetReasonCommand.Execute("Damaged");
        Assert.Equal("6.79", vm.RefundDueText);                          // exact, not cash-rounded
        await vm.ConfirmAsync();

        var ret = Assert.Single(f.Ctx.Receipts.ListPending(10), r => r.Kind == ReceiptKind.Return);
        Assert.True(ret.IsCredit);
        Assert.Empty(ret.Payments);
        Assert.Equal(-6.79m, ret.GrandTotal);
        Assert.False(Assert.Single(f.Output.Printed).OpenDrawer);
    }

    [Fact]
    public async Task Todays_bills_show_a_credit_bill_as_on_credit()
    {
        var vm = PayOnCredit();
        f.Dialogs.Pins.Enqueue("9999");
        vm.CompleteCommand.Execute(null);
        await vm.CreditCompletion!;

        var bills = new TodaysBillsViewModel(ctx, f.Session);

        Assert.Equal("On credit: AL AIN HOTEL 4STAR", Assert.Single(bills.Bills).PaidBy);
    }
}
