using TillPOS.Core.Catalog;
using TillPOS.Core.Money;

namespace TillPOS.Core.Pricing;

/// <summary>Chooses the single Pricing Rule for an item sold in a unit: highest priority, then most specific
/// (item code &gt; brand &gt; item group), then the biggest saving for the customer. A rule row that names a unit only applies
/// when the item is sold in that unit (e.g. an "OTR" pack offer applies to the pack's barcode, never to a single piece).</summary>
public sealed class PricingRuleSelector(ICatalog catalog, MoneySettings money, string priceList, string warehouse)
{
    public AppliedRule? Select(Item item, decimal priceListRate, decimal conversionFactor, DateOnly date, string uom)
    {
        var itemGroup = catalog.FindGroup(item.ItemGroup);
        return catalog.PricingRules()
            .Where(r => r.UnsupportedReason is null)
            .Where(r => (r.ValidFrom is null || r.ValidFrom <= date) && (r.ValidUpto is null || r.ValidUpto >= date))
            .Where(r => string.IsNullOrEmpty(r.ForPriceList) || r.ForPriceList == priceList)
            .Where(r => string.IsNullOrEmpty(r.Warehouse) || r.Warehouse == warehouse)
            .Select(r => Match(r, item, itemGroup, uom))
            .Where(x => x.Specificity > 0)
            .OrderByDescending(x => x.Rule.Priority)
            .ThenByDescending(x => x.Specificity)
            .ThenByDescending(x => priceListRate - LineMath.RateAfterRule(priceListRate, conversionFactor, x.Applied, money))
            .ThenBy(x => x.Rule.Name, StringComparer.Ordinal)
            .Select(x => x.Applied)
            .FirstOrDefault();
    }

    /// <summary>Specificity 3 = item code, 2 = brand, 1 = item group (incl. parent groups), 0 = no row applies. When a row naming
    /// the unit and a row for any unit both apply, the one naming the unit is used.</summary>
    private (PricingRule Rule, int Specificity, AppliedRule Applied) Match(PricingRule rule, Item item, ItemGroupNode? itemGroup, string uom)
    {
        var rows = rule.RowsFor(uom).Where(r => rule.ApplyOn switch
        {
            RuleApplyOn.ItemCode => r.Target == item.ItemCode,
            RuleApplyOn.Brand => item.Brand is not null && r.Target == item.Brand,
            RuleApplyOn.ItemGroup => itemGroup is not null && Contains(catalog.FindGroup(r.Target), itemGroup),
            _ => false,
        }).ToList();
        var specificity = rows.Count == 0 ? 0 : rule.ApplyOn switch
        {
            RuleApplyOn.ItemCode => 3,
            RuleApplyOn.Brand => 2,
            RuleApplyOn.ItemGroup => 1,
            _ => 0,
        };
        var applied = new AppliedRule(rule.Name, rule.Kind, rule.Value) { ForUnitOfSale = rows.Any(r => !string.IsNullOrEmpty(r.Uom)) };
        return (rule, specificity, applied);
    }

    private static bool Contains(ItemGroupNode? ancestor, ItemGroupNode node) =>
        ancestor is not null && ancestor.Lft <= node.Lft && node.Rgt <= ancestor.Rgt;
}
