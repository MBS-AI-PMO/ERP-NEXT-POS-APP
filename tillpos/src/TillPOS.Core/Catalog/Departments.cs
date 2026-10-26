namespace TillPOS.Core.Catalog;

/// <summary>The department of an item for the shift report: its item group's ancestor two levels below the root, as the shop's
/// tree is All Item Groups &gt; Products &gt; {BAKERY, BUTCHERY, …} (beside Products sit Raw Material, Services, …). A bread
/// item in All Item Groups &gt; Products &gt; BAKERY &gt; Bread &gt; White Bread is in BAKERY; an item in a group nearer the root
/// is in that group.</summary>
public static class Departments
{
    public const string Other = "OTHER";

    public static string Of(ICatalog catalog, string itemCode)
    {
        if (catalog.FindItem(itemCode) is not { } item || string.IsNullOrWhiteSpace(item.ItemGroup)) return Other;

        var path = new List<ItemGroupNode>();                 // the item's group first, the root last
        for (var group = catalog.FindGroup(item.ItemGroup); group is not null && path.Count < 100;
             group = group.Parent is { } parent ? catalog.FindGroup(parent) : null)
            path.Add(group);
        if (path.Count == 0) return item.ItemGroup;
        path.Reverse();                                      // the root first
        return path[Math.Min(DepartmentLevel, path.Count - 1)].Name;
    }

    /// <summary>Root = 0, Products = 1, the departments = 2.</summary>
    private const int DepartmentLevel = 2;
}
