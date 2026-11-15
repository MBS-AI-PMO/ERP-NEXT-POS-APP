using TillPOS.Core.Customers;
using TillPOS.Core.Sales;
using TillPOS.Tests.Fakes;
using static TillPOS.Tests.TestUtil;

namespace TillPOS.Tests.Core;

public class CustomerTests
{
    [Theory]
    [InlineData("AAM00124581", true)]
    [InlineData(" aam00124581 ", true)]
    [InlineData("AAM0012458", false)]
    [InlineData("AAM0012458X", false)]
    [InlineData("6291104180031", false)]
    public void Member_codes_are_AAM_and_eight_digits(string code, bool expected) => Assert.Equal(expected, CustomerCodes.IsMemberCode(code));

    [Theory]
    [InlineData("050 123 4567", "501234567")]
    [InlineData("501234567", "501234567")]
    [InlineData("+971-50-1234567", "501234567")]
    [InlineData("00971501234567", "501234567")]
    [InlineData("٠٥٠١٢٣٤٥٦٧", "501234567")]
    [InlineData("06 7464499", "67464499")]
    [InlineData("4567", "4567")]
    [InlineData("Mr. Essa", "")]
    public void Phones_are_kept_as_national_digits(string typed, string expected) => Assert.Equal(expected, CustomerCodes.NationalDigits(typed));

    [Fact]
    public void History_adds_up_paid_and_credit_and_lists_the_newest_first()
    {
        var h = CustomerHistory.Of([
            new CustomerBill("SINV-1", new DateOnly(2026, 11, 1), 300m, 300m, false),
            new CustomerBill("POS-2", new DateOnly(2026, 11, 14), 50m, 0m, false),
            new CustomerBill("SINV-3", new DateOnly(2026, 11, 15), 200m, 200m, false),
            new CustomerBill("POS-4", new DateOnly(2026, 11, 10), -20m, 0m, true),
        ], recent: 3);

        Assert.Equal(4, h.Bills);
        Assert.Equal(530m, h.Total);
        Assert.Equal(500m, h.Unpaid);
        Assert.Equal(30m, h.Paid);
        Assert.Equal(new DateOnly(2026, 11, 15), h.LastPurchase);
        Assert.Equal(["SINV-3", "POS-2", "POS-4"], h.Recent.Select(b => b.Number));
    }

    [Fact]
    public void No_bills_is_an_empty_history()
    {
        var h = CustomerHistory.Of([]);

        Assert.Equal(0, h.Bills);
        Assert.Null(h.LastPurchase);
        Assert.Empty(h.Recent);
    }

    private static Cart NewCart()
    {
        var catalog = new InMemoryCatalog();
        catalog.Items.Add(new TillPOS.Core.Catalog.Item("MILK", "Milk", "Dairy", null, "PCS", false, true));
        catalog.Prices.Add(new TillPOS.Core.Catalog.ItemPrice("P", "MILK", "PCS", M("6.79"), null, null));
        return new Cart(new SaleContext(catalog, new TillPOS.Core.Money.MoneySettings(2, TillPOS.Core.Money.RoundingMethod.Bankers, 0.25m),
            "Standard Selling", "Stores", null, null, () => new DateOnly(2026, 11, 15)));
    }

    [Fact]
    public void A_customer_is_on_the_bill_until_it_is_cleared()
    {
        var cart = NewCart();
        var hotel = new TillCustomer("AL AIN HOTEL 4STAR", "AL AIN HOTEL 4STAR", Group: "Commercial");

        cart.Attach(hotel);
        Assert.Same(hotel, cart.Customer);
        cart.AddItem("MILK");

        cart.Clear();
        Assert.Null(cart.Customer);

        cart.Attach(hotel);
        cart.Detach();
        Assert.Null(cart.Customer);
    }

    [Fact]
    public void The_receipt_carries_the_customer_and_a_return_keeps_it()
    {
        var store = new InMemoryReceiptStore();
        var cart = NewCart();
        cart.AddItem("MILK");
        cart.Attach(new TillCustomer("CUST-0007", "Mr. ESSA", "+971501234567"));
        var plan = new TillPOS.Core.Payments.PaymentCalculator(cart.Context.Money).Plan(cart.Totals().GrandTotal, TillPOS.Core.Payments.Tender.Card());

        var receipt = new SaleRecorder(store, 1, new TenderModes("Cash", "Card"), () => new DateTimeOffset(2026, 11, 15, 9, 0, 0, TimeSpan.FromHours(4)))
            .CompleteSale(cart, plan, "c", "S1");

        Assert.Equal("CUST-0007", receipt.Customer);
        Assert.Equal("Mr. ESSA", receipt.CustomerName);
        Assert.Null(cart.Customer);
    }

    [Fact]
    public void A_bill_without_a_customer_stays_on_the_counters_default_customer()
    {
        var store = new InMemoryReceiptStore();
        var cart = NewCart();
        cart.AddItem("MILK");
        var plan = new TillPOS.Core.Payments.PaymentCalculator(cart.Context.Money).Plan(cart.Totals().GrandTotal, TillPOS.Core.Payments.Tender.Card());

        var receipt = new SaleRecorder(store, 1, new TenderModes("Cash", "Card"), () => DateTimeOffset.Now).CompleteSale(cart, plan, "c", "S1");

        Assert.Null(receipt.Customer);
        Assert.Null(receipt.CustomerName);
    }
}
