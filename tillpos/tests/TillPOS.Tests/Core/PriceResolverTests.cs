using TillPOS.Core.Catalog;
using TillPOS.Core.Pricing;
using TillPOS.Tests.Fakes;
using static TillPOS.Tests.TestUtil;

namespace TillPOS.Tests.Core;

public class PriceResolverTests
{
    private static readonly DateOnly Today = new(2026, 10, 5);
    private readonly InMemoryCatalog catalog = InMemoryCatalog.WithStandardGroups();
    private readonly Item rice = new("RICE5", "Basmati Rice 5kg", "Rice", null, "Nos", false, true);

    private decimal? Price(string uom = "Nos", decimal cf = 1m, DateOnly? date = null) =>
        new PriceResolver(catalog).PriceListRate(rice, uom, cf, date ?? Today);

    [Fact]
    public void Uses_price_valid_today()
    {
        catalog.Prices.Add(new ItemPrice("P1", "RICE5", "Nos", M("2150"), null, null));
        Assert.Equal(M("2150"), Price());
    }

    [Fact]
    public void Latest_valid_from_wins_once_it_starts()
    {
        catalog.Prices.Add(new ItemPrice("P1", "RICE5", "Nos", M("2150"), null, null));
        catalog.Prices.Add(new ItemPrice("P2", "RICE5", "Nos", M("2000"), new DateOnly(2026, 10, 10), null));
        Assert.Equal(M("2150"), Price());
        Assert.Equal(M("2000"), Price(date: new DateOnly(2026, 10, 12)));
    }

    [Fact]
    public void Expired_price_is_ignored()
    {
        catalog.Prices.Add(new ItemPrice("P1", "RICE5", "Nos", M("2150"), null, new DateOnly(2026, 10, 1)));
        Assert.Null(Price());
    }

    [Fact]
    public void Blank_uom_price_counts_as_stock_uom()
    {
        catalog.Prices.Add(new ItemPrice("P1", "RICE5", null, M("2150"), null, null));
        Assert.Equal(M("2150"), Price());
    }

    [Fact]
    public void Falls_back_to_stock_uom_price_times_conversion_factor()
    {
        catalog.Prices.Add(new ItemPrice("P1", "RICE5", "Nos", M("2.00"), null, null));
        Assert.Equal(M("24.00"), Price("Box", 12m));
    }

    [Fact]
    public void Uom_specific_price_beats_fallback()
    {
        catalog.Prices.Add(new ItemPrice("P1", "RICE5", "Nos", M("2.00"), null, null));
        catalog.Prices.Add(new ItemPrice("P2", "RICE5", "Box", M("20.00"), null, null));
        Assert.Equal(M("20.00"), Price("Box", 12m));
    }

    [Fact]
    public void No_price_returns_null() => Assert.Null(Price());

    // ---- 1.7.2: ERPNext reads "Box" and "BOX" as one unit, so the till must too ----

    [Fact]
    public void Unit_price_is_found_whatever_its_capitals()
    {
        catalog.Prices.Add(new ItemPrice("P1", "RICE5", "Nos", M("7.50"), null, null));
        catalog.Prices.Add(new ItemPrice("P2", "RICE5", "SET", M("13.50"), null, null));
        Assert.Equal(M("13.50"), Price("Set", 3m));          // not 3 x 7.50
    }

    [Fact]
    public void Stock_unit_price_is_found_whatever_its_capitals()
    {
        catalog.Prices.Add(new ItemPrice("P1", "RICE5", "NOS", M("7.50"), null, null));
        Assert.Equal(M("7.50"), Price("Nos"));
        Assert.Equal(M("22.50"), Price("Box", 3m));
    }

    [Fact]
    public void Latest_price_wins_across_spellings_of_one_unit()
    {
        catalog.Prices.Add(new ItemPrice("P1", "RICE5", "Box", M("20"), new DateOnly(2026, 9, 1), null));
        catalog.Prices.Add(new ItemPrice("P2", "RICE5", "BOX", M("18"), new DateOnly(2026, 10, 1), null));
        Assert.Equal(M("18"), Price("Box", 3m));
    }
}
