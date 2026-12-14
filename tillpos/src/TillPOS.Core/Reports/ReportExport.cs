using System.Globalization;

namespace TillPOS.Core.Reports;

/// <summary>One Excel export of the Reports window: the till (e.g. "TILL2"), the report ("Sales by type", or "All reports"),
/// the filters it was made with (written at the top), and one sheet per report with its header and rows. Row values are
/// numbers (int, decimal) or text.</summary>
public sealed record ReportExport(string Till, string Report, ReportFilter Filter,
    IReadOnlyList<(string Sheet, IReadOnlyList<string> Header, IReadOnlyList<IReadOnlyList<object?>> Rows)> Sheets)
{
    /// <summary>The fixed folder exports are saved in (created when needed; not configurable in this version).</summary>
    public const string Folder = @"C:\TillPOS Reports\";

    /// <summary>Extra lines written under the filters of a sheet (by sheet name), e.g. the item search and department that
    /// narrowed the Item movement; none by default.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Notes { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>"TILL1 Sales by type 2026-11-01 to 2026-11-30.xlsx".</summary>
    public string FileName =>
        $"{Till} {Report} {Filter.From.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} to {Filter.To.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.xlsx";
}

/// <summary>Writes a report export as an .xlsx file named <see cref="ReportExport.FileName"/> in <paramref name="folder"/> (creating
/// the folder when needed) and returns the file's full path; throws when it cannot be written.</summary>
public interface IReportExporter
{
    string Save(ReportExport export, string folder);
}
