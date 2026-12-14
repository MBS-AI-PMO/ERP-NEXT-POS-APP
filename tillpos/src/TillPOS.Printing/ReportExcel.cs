using System.Globalization;
using ClosedXML.Excel;
using TillPOS.Core.Reports;

namespace TillPOS.Printing;

/// <summary>Writes a Reports export as an .xlsx: one sheet per report, the filters above the header, numbers as real numbers
/// (decimals shown as #,##0.00). Never overwrites: a taken file name gets " (2)", " (3)" ... before ".xlsx".</summary>
public sealed class ReportExcel : IReportExporter
{
    private const string MoneyFormat = "#,##0.00";

    public string Save(ReportExport export, string folder)
    {
        Directory.CreateDirectory(folder);
        using var book = new XLWorkbook();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (sheetName, header, rows) in export.Sheets)
            Write(book.Worksheets.Add(UniqueName(sheetName, used)), export, export.Notes.GetValueOrDefault(sheetName) ?? [], header, rows);
        if (book.Worksheets.Count == 0) book.Worksheets.Add("Report");

        var path = FreePath(folder, export.FileName);
        book.SaveAs(path);
        return path;
    }

    private static void Write(IXLWorksheet sheet, ReportExport export, IReadOnlyList<string> notes, IReadOnlyList<string> header,
        IReadOnlyList<IReadOnlyList<object?>> rows)
    {
        var f = export.Filter;
        string Day(DateOnly d) => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        string[] top =
        [
            $"{export.Till} - {export.Report} - {Day(f.From)} to {Day(f.To)}",
            "Cashier: " + (string.IsNullOrWhiteSpace(f.Cashier) ? "All" : f.Cashier),
            "Counter: " + (string.IsNullOrWhiteSpace(f.Counter) ? "All" : f.Counter),
            "Payment: " + f.Payment,
            "Grouped by: " + f.Grouping,
            .. notes,
        ];
        var row = 1;
        foreach (var text in top) sheet.Cell(row++, 1).Value = text;
        sheet.Cell(1, 1).Style.Font.Bold = true;
        row++;
        var headerRow = row;

        for (var c = 0; c < header.Count; c++)
        {
            var cell = sheet.Cell(row, c + 1);
            cell.Value = header[c];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.LightGray;
        }
        row++;
        foreach (var values in rows)
        {
            for (var c = 0; c < values.Count; c++)
            {
                var cell = sheet.Cell(row, c + 1);
                switch (values[c])
                {
                    case null: break;
                    case decimal d: cell.Value = d; cell.Style.NumberFormat.Format = MoneyFormat; break;
                    case int i: cell.Value = i; break;
                    case long l: cell.Value = l; break;
                    case double x: cell.Value = x; cell.Style.NumberFormat.Format = MoneyFormat; break;
                    case IFormattable v: cell.Value = v.ToString(null, CultureInfo.InvariantCulture); break;
                    default: cell.Value = values[c]!.ToString() ?? ""; break;
                }
            }
            row++;
        }
        // Widths come from the table rows only, so the long filter line above does not stretch column A.
        if (header.Count > 0) sheet.Columns(1, header.Count).AdjustToContents(headerRow - 1, Math.Max(headerRow - 1, row - 1));
    }

    /// <summary>A valid Excel sheet name: no [ ] : * ? / \, at most 31 characters, not blank, not already used.</summary>
    private static string UniqueName(string name, HashSet<string> used)
    {
        var clean = string.Join(' ', new string(name.Select(ch => "[]:*?/\\".IndexOf(ch) < 0 ? ch : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim('\'');
        if (clean.Length == 0) clean = "Sheet";
        if (clean.Length > 31) clean = clean[..31].TrimEnd();
        var candidate = clean;
        for (var n = 2; !used.Add(candidate); n++)
        {
            var suffix = $" ({n})";
            candidate = (clean.Length + suffix.Length > 31 ? clean[..(31 - suffix.Length)] : clean) + suffix;
        }
        return candidate;
    }

    private static string FreePath(string folder, string fileName)
    {
        var path = Path.Combine(folder, fileName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (var n = 2; File.Exists(path); n++) path = Path.Combine(folder, $"{stem} ({n}){ext}");
        return path;
    }
}
