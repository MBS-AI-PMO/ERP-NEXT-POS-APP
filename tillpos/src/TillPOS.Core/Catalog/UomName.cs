namespace TillPOS.Core.Catalog;

/// <summary>Compares unit names the way ERPNext does: its database ignores capitals, so "Box" on a barcode and "BOX" on a
/// price are one unit.</summary>
public static class UomName
{
    public static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
