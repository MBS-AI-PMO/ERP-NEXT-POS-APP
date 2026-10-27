using TillPOS.Core.Money;

namespace TillPOS.Core.Pricing;

public static class LineMath
{
    /// <summary>Unit rate after an offer, rounded to currency precision and never negative.
    /// Amount and Rate rules are defined per stock unit, so they scale with the conversion factor — unless the rule's row names
    /// the unit sold (<see cref="AppliedRule.ForUnitOfSale"/>), when they are for that unit as they stand.</summary>
    public static decimal RateAfterRule(decimal priceListRate, decimal conversionFactor, AppliedRule? rule, MoneySettings money)
    {
        priceListRate = Rounder.Round(priceListRate, money);
        if (rule is null) return priceListRate;
        // ERPNext only overrides the price when the rule's rate is set: a Rate rule left at 0 keeps the normal price.
        if (rule.Kind == RuleKind.Rate && rule.Value <= 0m) return priceListRate;
        if (rule.ForUnitOfSale) conversionFactor = 1m;
        var rate = rule.Kind switch
        {
            RuleKind.DiscountPercentage => priceListRate * (1m - rule.Value / 100m),
            RuleKind.DiscountAmount => priceListRate - rule.Value * conversionFactor,
            RuleKind.Rate => rule.Value * conversionFactor,
            _ => priceListRate,
        };
        return Math.Max(0m, Rounder.Round(rate, money));
    }
}
