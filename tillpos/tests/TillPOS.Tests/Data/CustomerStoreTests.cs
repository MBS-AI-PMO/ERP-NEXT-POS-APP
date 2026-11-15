using TillPOS.Core.Customers;
using TillPOS.Data;

namespace TillPOS.Tests.Data;

public sealed class CustomerStoreTests : IDisposable
{
    private readonly TempDb temp = new();
    private readonly CustomerStore store;

    public CustomerStoreTests()
    {
        store = new CustomerStore(temp.Db);
        store.Upsert([
            new TillCustomer("AL AIN HOTEL 4STAR", "AL AIN HOTEL 4STAR", Group: "Commercial"),
            new TillCustomer("AL AIN PALACE HOTEL", "AL AIN PALACE HOTEL", "+971 50 123 4567", Group: "Commercial"),
            new TillCustomer("Mr. ESSA", "Mr. ESSA", "055-765-4321", "AAM00124581", "Individual"),
            new TillCustomer("Walk-In Customer", "Walk-In Customer", Group: "Individual"),
        ]);
    }

    public void Dispose() => temp.Dispose();

    [Theory]
    [InlineData("hotel", new[] { "AL AIN HOTEL 4STAR", "AL AIN PALACE HOTEL" })]
    [InlineData("palace", new[] { "AL AIN PALACE HOTEL" })]
    [InlineData("essa", new[] { "Mr. ESSA" })]
    [InlineData("050 123 4567", new[] { "AL AIN PALACE HOTEL" })]
    [InlineData("+971501234567", new[] { "AL AIN PALACE HOTEL" })]
    [InlineData("4567", new[] { "AL AIN PALACE HOTEL" })]
    [InlineData("0557654321", new[] { "Mr. ESSA" })]
    [InlineData("AAM00124581", new[] { "Mr. ESSA" })]
    [InlineData("aam00124581", new[] { "Mr. ESSA" })]
    [InlineData("nobody", new string[0])]
    [InlineData("100%", new string[0])]
    public void Search_finds_customers_by_name_phone_or_member_number(string text, string[] expected) =>
        Assert.Equal(expected, store.Search(text).Select(c => c.Id));

    [Fact]
    public void An_empty_search_lists_everyone_by_name()
    {
        Assert.Equal(["AL AIN HOTEL 4STAR", "AL AIN PALACE HOTEL", "Mr. ESSA", "Walk-In Customer"], store.Search("").Select(c => c.Id));
        Assert.Equal(4, store.Count());
    }

    [Fact]
    public void A_member_card_finds_its_customer()
    {
        Assert.Equal("Mr. ESSA", store.FindByMemberNo(" aam00124581")!.Id);
        Assert.Null(store.FindByMemberNo("AAM99999999"));
    }

    [Fact]
    public void A_changed_customer_is_updated_and_a_deleted_one_is_gone()
    {
        store.Upsert([new TillCustomer("Mr. ESSA", "Essa Al Ali", "0509998887", null, "Individual")]);
        Assert.Equal("Essa Al Ali", store.Find("Mr. ESSA")!.Name);
        Assert.Equal(["Mr. ESSA"], store.Search("8887").Select(c => c.Id));
        Assert.Empty(store.Search("7654321"));

        store.Delete("Mr. ESSA");
        Assert.Null(store.Find("Mr. ESSA"));
        Assert.Equal(3, store.Count());
    }

    [Fact]
    public void A_customer_deleted_in_erpnext_is_removed_by_the_deletion_feed()
    {
        new CatalogStore(temp.Db).DeleteDocument("Customer", "AL AIN HOTEL 4STAR");

        Assert.Null(store.Find("AL AIN HOTEL 4STAR"));
    }
}
