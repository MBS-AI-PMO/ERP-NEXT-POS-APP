using System.Globalization;
using System.Text.Json;
using TillPOS.Core.Shifts;

namespace TillPOS.Data;

/// <summary>A Day End report as it was printed.</summary>
public sealed record DayEndRecord(long Id, DateTimeOffset RanAt, string RunBy, DayEndReportData Data);

/// <summary>The till's Day End reports, and which closed shifts are still waiting for one.</summary>
public sealed class DayEndStore(TillDb db)
{
    /// <summary>The closed shifts not yet on a Day End report, oldest first.</summary>
    public IReadOnlyList<(ShiftOpening Opening, ShiftClosing Closing)> ShiftsToReport()
    {
        using var c = db.Open();
        return c.Query("SELECT opening_json, closing_json FROM shift WHERE closed_at IS NOT NULL AND day_end_id IS NULL ORDER BY opened_at, client_id",
            r => (JsonSerializer.Deserialize<ShiftOpening>(r.GetString(0))!, JsonSerializer.Deserialize<ShiftClosing>(r.GetString(1))!));
    }

    /// <summary>Saves the report and takes its shifts off the waiting list, together.</summary>
    public DayEndRecord Record(DateTimeOffset ranAt, string runBy, DayEndReportData data)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        c.Exec(tx, "INSERT INTO day_end (ran_at, run_by, json) VALUES (@at, @by, @j)",
            ("@at", ranAt.ToString("O", CultureInfo.InvariantCulture)), ("@by", runBy), ("@j", JsonSerializer.Serialize(data)));
        var id = Convert.ToInt64(c.Scalar(tx, "SELECT last_insert_rowid()"), CultureInfo.InvariantCulture);
        foreach (var shift in data.Shifts)
            c.Exec(tx, "UPDATE shift SET day_end_id = @d WHERE client_id = @s", ("@d", id), ("@s", shift.ClientId));
        tx.Commit();
        return new DayEndRecord(id, ranAt, runBy, data);
    }

    /// <summary>The newest Day End report, or null before the first.</summary>
    public DayEndRecord? Latest()
    {
        using var c = db.Open();
        return c.Query("SELECT id, ran_at, run_by, json FROM day_end ORDER BY id DESC LIMIT 1",
            r => new DayEndRecord(r.GetInt64(0), DateTimeOffset.Parse(r.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                r.GetString(2), JsonSerializer.Deserialize<DayEndReportData>(r.GetString(3))!)).FirstOrDefault();
    }
}
