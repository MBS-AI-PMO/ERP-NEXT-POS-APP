using System.Globalization;
using TillPOS.Core.Catalog;

namespace TillPOS.Core.Pricing;

public enum RuleApplyOn { ItemCode, ItemGroup, Brand }

public enum RuleKind { DiscountPercentage, DiscountAmount, Rate }

/// <summary>An ERPNext selling Pricing Rule reduced to what the till supports.
/// UnsupportedReason != null means the rule is stored but never applied.</summary>
public sealed record PricingRule(
    string Name,
    RuleApplyOn ApplyOn,
    IReadOnlyList<string> Targets,
    RuleKind Kind,
    decimal Value,
    int Priority,
    DateOnly? ValidFrom,
    DateOnly? ValidUpto,
    string? ForPriceList,
    string? Warehouse,
    string? UnsupportedReason)
{
    /// <summary>The rule's rows (item code, item group or brand) with the unit each names, as in ERPNext: a row with a unit
    /// applies only when the item is sold in that unit; a row without one applies to every unit. Null on rules stored before
    /// 1.3.0 (no row named a unit then: such rules were not supported).</summary>
    public IReadOnlyList<RuleRow>? Rows { get; init; }

    /// <summary>The rows that apply to an item sold in <paramref name="uom"/>.</summary>
    public IEnumerable<RuleRow> RowsFor(string uom) =>
        (Rows ?? Targets.Select(t => new RuleRow(t, null))).Where(r => string.IsNullOrEmpty(r.Uom) || UomName.Same(r.Uom, uom));
}

/// <summary>One row of a Pricing Rule: its item code / item group / brand and the unit it is limited to (null = any).</summary>
public sealed record RuleRow(string Target, string? Uom);

/// <summary>The rule chosen for a line. <see cref="ForUnitOfSale"/>: the matching row names the unit the item is sold in, so an
/// amount or rate is for that unit as it stands (ERPNext does not scale it by the conversion factor).</summary>
public sealed record AppliedRule(string RuleName, RuleKind Kind, decimal Value)
{
    public bool ForUnitOfSale { get; init; }

    public string Label => Kind switch
    {
        RuleKind.DiscountPercentage => Value.ToString("0.##", CultureInfo.InvariantCulture) + "% OFF",
        RuleKind.DiscountAmount => Value.ToString("0.00", CultureInfo.InvariantCulture) + " OFF",
        _ => "OFFER",
    };
}
