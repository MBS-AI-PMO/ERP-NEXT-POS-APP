using TillPOS.Core.Catalog;
using TillPOS.Core.Money;
using TillPOS.Core.Pricing;
using TillPOS.Tests.Fakes;
using static TillPOS.Tests.TestUtil;

namespace TillPOS.Tests.Core;

public class PricingRuleSelectorTests
{
    private static readonly DateOnly Today = new(2026, 10, 5);
    private readonly InMemoryCatalog catalog = InMemoryCatalog.WithStandardGroups();
    private readonly Item rice = new("RICE5", "Basmati Rice 5kg", "Rice", "Tilda", "Nos", false, true);

    private static PricingRule Rule(string name, RuleApplyOn on, string target, string pct, int priority = 0,
        DateOnly? from = null, DateOnly? upto = null, string? priceList = null, string? warehouse = null, string? unsupported = null,
        RuleKind kind = RuleKind.DiscountPercentage) =>
        new(name, on, [target], kind, M(pct), priority, from, upto, priceList, warehouse, unsupported);

    private AppliedRule? Select(DateOnly? date = null) =>
        new PricingRuleSelector(catalog, new MoneySettings(), "Retail", "Stores - S").Select(rice, M("2150"), 1m, date ?? Today, "Nos");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Full_tie_is_broken_by_rule_name(bool reversed)
    {
        var rules = new[] { Rule("R-B", RuleApplyOn.ItemCode, "RICE5", "10"), Rule("R-A", RuleApplyOn.ItemCode, "RICE5", "10") };
        catalog.Rules.AddRange(reversed ? rules.Reverse() : rules);
        Assert.Equal("R-A", Select()!.RuleName);
    }

    [Fact]
    public void No_rules_means_no_offer() => Assert.Null(Select());

    [Fact]
    public void Item_code_rule_applies()
    {
        catalog.Rules.Add(Rule("R-ITEM", RuleApplyOn.ItemCode, "RICE5", "10"));
        Assert.Equal("R-ITEM", Select()!.RuleName);
    }

    [Fact]
    public void Brand_rule_applies()
    {
        catalog.Rules.Add(Rule("R-BRAND", RuleApplyOn.Brand, "Tilda", "7"));
        Assert.Equal("R-BRAND", Select()!.RuleName);
    }

    [Fact]
    public void Parent_group_rule_applies_to_child_group_items()
    {
        catalog.Rules.Add(Rule("R-FOOD", RuleApplyOn.ItemGroup, "Food", "5"));
        Assert.Equal("R-FOOD", Select()!.RuleName);
    }

    [Fact]
    public void Sibling_group_rule_does_not_apply()
    {
        catalog.Rules.Add(Rule("R-DAIRY", RuleApplyOn.ItemGroup, "Dairy", "5"));
        Assert.Null(Select());
    }

    [Fact]
    public void Item_code_beats_brand_beats_group_at_equal_priority()
    {
        catalog.Rules.Add(Rule("R-FOOD", RuleApplyOn.ItemGroup, "Food", "30"));
        catalog.Rules.Add(Rule("R-BRAND", RuleApplyOn.Brand, "Tilda", "20"));
        Assert.Equal("R-BRAND", Select()!.RuleName);
        catalog.Rules.Add(Rule("R-ITEM", RuleApplyOn.ItemCode, "RICE5", "10"));
        Assert.Equal("R-ITEM", Select()!.RuleName);
    }

    [Fact]
    public void Higher_priority_beats_more_specific()
    {
        catalog.Rules.Add(Rule("R-ITEM", RuleApplyOn.ItemCode, "RICE5", "10", priority: 1));
        catalog.Rules.Add(Rule("R-FOOD", RuleApplyOn.ItemGroup, "Food", "5", priority: 5));
        Assert.Equal("R-FOOD", Select()!.RuleName);
    }

    [Fact]
    public void Tie_goes_to_the_bigger_saving_for_the_customer()
    {
        catalog.Rules.Add(Rule("R-PCT", RuleApplyOn.ItemCode, "RICE5", "10"));                         // saves 215
        catalog.Rules.Add(Rule("R-AMT", RuleApplyOn.ItemCode, "RICE5", "300", kind: RuleKind.DiscountAmount)); // saves 300
        Assert.Equal("R-AMT", Select()!.RuleName);
    }

    [Fact]
    public void Rules_outside_their_dates_are_ignored()
    {
        catalog.Rules.Add(Rule("R-OLD", RuleApplyOn.ItemCode, "RICE5", "10", upto: new DateOnly(2026, 10, 4)));
        catalog.Rules.Add(Rule("R-NEW", RuleApplyOn.ItemCode, "RICE5", "10", from: new DateOnly(2026, 10, 6)));
        Assert.Null(Select());
        Assert.Equal("R-NEW", Select(new DateOnly(2026, 10, 6))!.RuleName);
    }

    [Fact]
    public void Rules_for_other_price_lists_or_warehouses_are_ignored()
    {
        catalog.Rules.Add(Rule("R-WHOLESALE", RuleApplyOn.ItemCode, "RICE5", "10", priceList: "Wholesale"));
        catalog.Rules.Add(Rule("R-OTHER-WH", RuleApplyOn.ItemCode, "RICE5", "10", warehouse: "Branch - S"));
        Assert.Null(Select());
    }

    [Fact]
    public void Unsupported_rules_are_never_applied()
    {
        catalog.Rules.Add(Rule("R-QTY", RuleApplyOn.ItemCode, "RICE5", "50", unsupported: "quantity conditions are not supported"));
        Assert.Null(Select());
    }

    // ---- 1.3.0: rows that name a unit (the shop's offers: "PROMO-MIDWEEK OFFER-<item>-<uom>") ----

    private AppliedRule? SelectIn(string uom, decimal plr, decimal cf) =>
        new PricingRuleSelector(catalog, new MoneySettings(), "Retail", "Stores - S").Select(rice, plr, cf, Today, uom);

    private static PricingRule RateFor(string name, string uom, string rate) =>
        new PricingRule(name, RuleApplyOn.ItemCode, ["RICE5"], RuleKind.Rate, M(rate), 0, null, null, null, null, null)
            { Rows = [new RuleRow("RICE5", uom)] };

    [Fact]
    public void A_rule_row_naming_the_unit_applies_only_to_that_unit()
    {
        catalog.Rules.Add(RateFor("R-OTR", "OTR", "14.50"));

        var pack = SelectIn("OTR", M("15.99"), 4m);
        Assert.Equal("R-OTR", pack!.RuleName);
        Assert.True(pack.ForUnitOfSale);
        Assert.Null(SelectIn("Nos", M("4.50"), 1m));          // a single piece never gets the pack offer
    }

    [Fact]
    public void A_rate_for_the_unit_sold_is_not_scaled_by_the_pack_size()
    {
        var pack = new AppliedRule("R-OTR", RuleKind.Rate, M("14.50")) { ForUnitOfSale = true };
        var perStockUnit = new AppliedRule("R-ANY", RuleKind.Rate, M("14.50"));

        Assert.Equal(M("14.50"), LineMath.RateAfterRule(M("15.99"), 4m, pack, new MoneySettings()));
        Assert.Equal(M("58.00"), LineMath.RateAfterRule(M("70.00"), 4m, perStockUnit, new MoneySettings()));   // as before
    }

    [Fact]
    public void A_row_without_a_unit_still_applies_to_every_unit()
    {
        catalog.Rules.Add(new PricingRule("R-ANY", RuleApplyOn.ItemCode, ["RICE5"], RuleKind.DiscountPercentage, 10m, 0, null, null, null, null, null)
            { Rows = [new RuleRow("RICE5", null)] });

        Assert.False(SelectIn("OTR", M("15.99"), 4m)!.ForUnitOfSale);
        Assert.Equal("R-ANY", SelectIn("Nos", M("4.50"), 1m)!.RuleName);
    }

    [Fact]
    public void Item_group_rows_can_name_a_unit_too()
    {
        catalog.Rules.Add(new PricingRule("R-FOOD-KG", RuleApplyOn.ItemGroup, ["Food"], RuleKind.DiscountPercentage, 5m, 0, null, null, null, null, null)
            { Rows = [new RuleRow("Food", "Kg")] });

        Assert.Equal("R-FOOD-KG", SelectIn("Kg", M("10"), 1m)!.RuleName);
        Assert.Null(SelectIn("Nos", M("10"), 1m));
    }

    [Fact]
    public void A_rate_rule_left_at_zero_keeps_the_normal_price_as_in_erpnext()
    {
        var blank = new AppliedRule("R-DRAFT", RuleKind.Rate, 0m) { ForUnitOfSale = true };
        Assert.Equal(M("4.50"), LineMath.RateAfterRule(M("4.50"), 1m, blank, new MoneySettings()));
    }

    [Fact]
    public void A_rule_row_matches_its_unit_whatever_the_capitals()
    {
        catalog.Rules.Add(RateFor("R-BOX", "BOX", "14.50"));
        Assert.True(SelectIn("Box", M("15.99"), 4m)!.ForUnitOfSale);
        Assert.Null(SelectIn("Nos", M("4.50"), 1m));
    }
}
