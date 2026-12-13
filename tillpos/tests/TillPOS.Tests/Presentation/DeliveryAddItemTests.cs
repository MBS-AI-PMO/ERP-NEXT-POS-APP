using TillPOS.Core.Catalog;
using TillPOS.Core.Payments;
using TillPOS.Core.Sales;
using TillPOS.Presentation;
using static TillPOS.Tests.TestUtil;

namespace TillPOS.Tests.Presentation;

/// <summary>Items added to a delivery before it is paid: scanned or picked (F2) on the Deliveries screen, at today's price, saved
/// at once; the amount to collect follows and the payment takes the new lines.</summary>
public sealed class DeliveryAddItemTests : IDisposable
{
    private readonly PresentationFixture f = new();
    private readonly SaleViewModel sale;

    public DeliveryAddItemTests()
    {
        f.LogInWithOpenShift();
        sale = new SaleViewModel(f.Ctx, f.Session, new SupervisorGate(f.Ctx, f.Session),
            (s, kind) => new PaymentViewModel(f.Ctx, f.Session, s, kind), () => new object());
        f.Navigator.Show(sale);
    }

    public void Dispose() => f.Dispose();

    /// <summary>Two milks (13.58) as a delivery, and the Deliveries screen opened on it.</summary>
    private (Delivery Delivery, DeliveriesViewModel Screen) MakeAndOpen()
    {
        sale.Scan("111");
        sale.Scan("111");
        f.Dialogs.ConfirmAnswers.Enqueue(true);
        sale.MakeDelivery();
        var d = Assert.Single(f.Ctx.Deliveries.Open());
        sale.OpenDeliveries(d.ClientId);
        return (d, Assert.IsType<DeliveriesViewModel>(f.Navigator.Current));
    }

    [Fact]
    public void Scanning_an_item_adds_it_to_the_open_delivery_and_saves_the_new_amount()
    {
        var (d, vm) = MakeAndOpen();

        vm.Scan("000089");                                           // cucumber, by its barcode

        var stored = f.Ctx.Deliveries.Get(d.ClientId)!;
        Assert.Equal(2, stored.Bill.Lines.Count);
        Assert.Contains(stored.Bill.Lines, l => l.ItemCode == "000089");
        Assert.True(stored.Bill.GrandTotal > M("13.58"));
        Assert.Equal(stored.CardToCollect, stored.Bill.GrandTotal);
        Assert.Equal(2, vm.SelectedLines.Count);
        Assert.False(vm.MessageIsError);
        Assert.StartsWith($"Added CUCUMBER/KIYAR to delivery {d.ClientId}: now collect", vm.Message);
        Assert.Contains("Reprint the slip", vm.Message);
        Assert.Equal(0, f.Dialogs.PinRequests);                      // adding needs no supervisor
    }

    [Fact]
    public void Scanning_an_item_already_on_the_delivery_raises_its_quantity_at_the_delivery_price()
    {
        var (d, vm) = MakeAndOpen();
        f.Catalog.Prices.RemoveAll(p => p.ItemCode == "MILK");
        f.Catalog.Prices.Add(new ItemPrice("P-MILK2", "MILK", "PCS", M("9.99"), null, null));   // price went up since

        vm.Scan("111");

        var line = Assert.Single(f.Ctx.Deliveries.Get(d.ClientId)!.Bill.Lines);
        Assert.Equal(3m, line.Qty);
        Assert.Equal(M("6.79"), line.Rate);
    }

    [Fact]
    public void F2_adds_the_item_picked_in_the_price_check()
    {
        var (d, vm) = MakeAndOpen();
        f.Dialogs.OnPriceCheck = _ => new PriceCheckPick("000089", IsItemCode: true);

        vm.AddItemCommand.Execute(null);

        Assert.Contains(f.Ctx.Deliveries.Get(d.ClientId)!.Bill.Lines, l => l.ItemCode == "000089");
        Assert.False(vm.MessageIsError);
    }

    [Fact]
    public void Closing_the_price_check_adds_nothing()
    {
        var (d, vm) = MakeAndOpen();
        f.Dialogs.OnPriceCheck = _ => null;

        vm.AddItemCommand.Execute(null);

        Assert.Single(f.Ctx.Deliveries.Get(d.ClientId)!.Bill.Lines);
    }

    [Fact]
    public void An_unknown_barcode_changes_nothing_and_says_so()
    {
        var (d, vm) = MakeAndOpen();

        vm.Scan("999999999");

        Assert.Single(f.Ctx.Deliveries.Get(d.ClientId)!.Bill.Lines);
        Assert.True(vm.MessageIsError);
        Assert.Equal("Unknown barcode 999999999", vm.Message);
    }

    [Fact]
    public void Without_a_delivery_an_item_scan_is_refused()
    {
        sale.OpenDeliveries(null);
        var vm = Assert.IsType<DeliveriesViewModel>(f.Navigator.Current);

        vm.Scan("111");
        Assert.True(vm.MessageIsError);
        Assert.Equal("Choose a delivery first, then scan the items to add.", vm.Message);

        vm.AddItemCommand.Execute(null);
        Assert.Equal("Choose a delivery first.", vm.Message);
    }

    [Fact]
    public void After_a_change_the_reprint_is_the_new_slip_and_then_copies_again()
    {
        var (d, vm) = MakeAndOpen();
        f.Output.Deliveries.Clear();
        vm.Scan("000089");

        vm.ReprintCommand.Execute(null);
        vm.ReprintCommand.Execute(null);

        Assert.Equal([false, true], f.Output.Deliveries.Select(p => p.Copy));
        Assert.Equal(2, f.Output.Deliveries[0].Delivery.Bill.Lines.Count);
    }

    [Fact]
    public void Paying_after_adding_charges_the_new_total_with_all_lines()
    {
        var (d, vm) = MakeAndOpen();
        vm.Scan("000089");
        var total = f.Ctx.Deliveries.Get(d.ClientId)!.Bill.GrandTotal;

        vm.PayCardCommand.Execute(null);
        Assert.IsType<PaymentViewModel>(f.Navigator.Current).CompleteCommand.Execute(null);

        var receipt = Assert.Single(f.Ctx.Receipts.ListPending(10));
        Assert.Equal(d.ClientId, receipt.ClientId);
        Assert.Equal(total, receipt.GrandTotal);
        Assert.Equal(2, receipt.Lines.Count);
        Assert.Empty(f.Ctx.Deliveries.Open());
    }
}
