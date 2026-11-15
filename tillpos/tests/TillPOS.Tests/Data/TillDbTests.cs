using TillPOS.Core.Sales;
using TillPOS.Core.Shifts;
using TillPOS.Data;

namespace TillPOS.Tests.Data;

public sealed class TillDbTests : IDisposable
{
    private readonly TempDb temp = new();

    public void Dispose() => temp.Dispose();

    private int UserVersion()
    {
        using var c = temp.Db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA user_version";
        return Convert.ToInt32(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private void SetUserVersion(int version)
    {
        using var c = temp.Db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"PRAGMA user_version = {version}";
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public void Migrate_brings_the_schema_to_this_builds_version_and_is_repeatable()
    {
        Assert.Equal(TillDb.SchemaVersion, UserVersion());
        temp.Db.Migrate();
        Assert.Equal(TillDb.SchemaVersion, UserVersion());
    }

    [Fact]
    public void A_database_of_a_newer_tillpos_is_refused()
    {
        SetUserVersion(TillDb.SchemaVersion + 1);

        var ex = Assert.Throws<InvalidOperationException>(() => temp.Db.Migrate());

        Assert.Equal($"This database was last used by a newer TillPOS (schema {TillDb.SchemaVersion + 1}). Install that version.", ex.Message);
        Assert.Equal(TillDb.SchemaVersion + 1, UserVersion());   // left as it was
    }

    [Fact]
    public void Upgrading_to_1_3_downloads_every_pricing_rule_again()
    {
        var kv = new CatalogStore(temp.Db);
        kv.SetValue("sync_mark:Pricing Rule", "{\"Modified\":\"2026-10-25 19:58:00\",\"Name\":\"PRLE-0076\"}");
        kv.SetValue("sync_mark:Item", "{\"Modified\":\"2026-10-26 22:23:15\",\"Name\":\"001109\"}");
        // Back to 1.2.0: the 1.4.0 step's column stays, so that step must not run again.
        using (var c = temp.Db.Open())
        using (var drop = c.CreateCommand())
        {
            drop.CommandText = "ALTER TABLE shift DROP COLUMN day_end_id; DROP TABLE day_end; DROP TABLE customer;";
            drop.ExecuteNonQuery();
        }
        SetUserVersion(12);

        temp.Db.Migrate();

        Assert.Null(kv.GetValue("sync_mark:Pricing Rule"));
        Assert.NotNull(kv.GetValue("sync_mark:Item"));      // only the rules are read again
    }

    [Fact]
    public void Upgrading_to_1_4_leaves_earlier_shifts_off_the_first_day_end_but_not_an_open_shift()
    {
        var shifts = new ShiftStore(temp.Db);
        var at = new DateTimeOffset(2026, 11, 3, 6, 0, 0, TimeSpan.FromHours(4));
        shifts.Open(new ShiftOpening("OLD", "c", "", at, [new ReceiptPayment("Cash", 100m)]));
        shifts.Close(new ShiftClosing("OLD", at.AddHours(8), [new ShiftModeSummary("Cash", 100m, 110m, 110m, 0m)], 1, 0, 10m, 9.52m, 0.48m));
        shifts.Open(new ShiftOpening("RUNNING", "c", "", at.AddHours(9), [new ReceiptPayment("Cash", 100m)]));
        using (var c = temp.Db.Open())
        using (var drop = c.CreateCommand())
        {
            drop.CommandText = "ALTER TABLE shift DROP COLUMN day_end_id; DROP TABLE day_end; DROP TABLE customer;";
            drop.ExecuteNonQuery();
        }
        SetUserVersion(13);

        temp.Db.Migrate();

        var dayEnds = new DayEndStore(temp.Db);
        Assert.Empty(dayEnds.ShiftsToReport());     // the old shift printed its own report long ago
        shifts.Close(new ShiftClosing("RUNNING", at.AddHours(17), [new ShiftModeSummary("Cash", 100m, 110m, 110m, 0m)], 1, 0, 10m, 9.52m, 0.48m));
        Assert.Equal(["RUNNING"], dayEnds.ShiftsToReport().Select(s => s.Opening.ClientId));
    }
}
