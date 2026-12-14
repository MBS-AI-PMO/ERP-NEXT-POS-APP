using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using TillPOS.Core.Sales;
using TillPOS.Core.Security;
using TillPOS.Core.Shifts;
using TillPOS.Presentation;
using Xunit.Abstractions;

namespace TillPOS.Tests.Presentation;

/// <summary>A test that runs only when the environment variable is set (perf tests are kept out of the normal suite).</summary>
public sealed class PerfFactAttribute : FactAttribute
{
    public const string Variable = "TILLPOS_PERF";

    public PerfFactAttribute()
    {
        if (Environment.GetEnvironmentVariable(Variable) != "1") Skip = $"Perf test: set {Variable}=1 to run it.";
    }
}

/// <summary>The Reports window over a busy till's full year: 250,000 bills (about 3 lines each; cash, card, split, credit and
/// returns over 365 days), with shifts, deliveries and approvals, in a real SQLite file through the real stores. Measures a
/// "Since the start" load, its peak managed memory, a filter change on the same period, and saving a sale while a load runs.
/// Run with: TILLPOS_PERF=1 dotnet test TillPOS.slnx --filter "Category=Perf" --logger "console;verbosity=detailed"</summary>
[Trait("Category", "Perf")]
public sealed class ReportsPerfTests(ITestOutputHelper output) : IDisposable
{
    private const int Bills = 250_000;
    private const int Days = 365;
    private static readonly TimeSpan Uae = TimeSpan.FromHours(4);
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };
    private readonly PresentationFixture f = new();

    public void Dispose() => f.Dispose();

    [PerfFact]
    public async Task A_full_year_loads_within_memory_and_a_sale_is_saved_quickly_meanwhile()
    {
        var seed = Stopwatch.StartNew();
        Seed();
        output.WriteLine($"Seeded {Bills:N0} bills in {seed.Elapsed.TotalSeconds:N1} s; db {new FileInfo(f.Temp.Path).Length / 1048576.0:N0} MB");

        var vm = new ReportsViewModel(f.Ctx, PresentationFixture.Sup, () => f.Clock.Now, NoExport.Instance);
        await vm.ApplyPresetCommand.ExecuteAsync("Since the start");
        output.WriteLine($"Since the start: {vm.From} to {vm.To}");

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var baseline = GC.GetTotalMemory(true);
        long peak = 0;
        using var sampling = new CancellationTokenSource();
        var sampler = Task.Run(async () =>
        {
            while (!sampling.IsCancellationRequested)
            {
                peak = Math.Max(peak, GC.GetTotalMemory(false));
                await Task.Delay(10);
            }
        });

        var load = Stopwatch.StartNew();
        vm.RefreshCommand.Execute(null);
        await vm.LoadTask;
        load.Stop();
        Assert.Equal("", vm.Message);
        Assert.Equal(Bills - Bills * 3 / 100, vm.Summary!.Bills);
        output.WriteLine($"Load (since the start): {load.Elapsed.TotalSeconds:N2} s");

        var regroup = Stopwatch.StartNew();
        vm.Payment = TillPOS.Core.Reports.PaymentFilter.Card;
        vm.Grouping = TillPOS.Core.Reports.ReportGrouping.Month;
        await vm.LoadTask;
        regroup.Stop();
        Assert.Equal(1, vm.RangeReads);
        output.WriteLine($"Payment + grouping change on the same period (in memory): {regroup.Elapsed.TotalSeconds:N2} s");

        sampling.Cancel();
        await sampler;
        var retained = GC.GetTotalMemory(true) - baseline;
        output.WriteLine($"Peak managed memory during load: {(peak - baseline) / 1048576.0:N0} MB above baseline ({peak / 1048576.0:N0} MB total)");
        output.WriteLine($"Kept after load (bills + reports): {retained / 1048576.0:N0} MB");
        output.WriteLine($"Process peak working set: {Process.GetCurrentProcess().PeakWorkingSet64 / 1048576.0:N0} MB");

        // A sale saved while a full load runs (forced re-read).
        vm.RefreshCommand.Execute(null);
        var reloading = vm.LoadTask;
        await Task.Delay(200);                                            // the read is under way
        var saves = new List<double>();
        for (var i = 0; i < 20 && !reloading.IsCompleted; i++)
        {
            var sale = Bill(Bills + i, f.Clock.Now.AddMinutes(-1), new Random(i));
            var watch = Stopwatch.StartNew();
            await Task.Run(() => f.Ctx.Receipts.Save(sale));
            saves.Add(watch.Elapsed.TotalMilliseconds);
            await Task.Delay(50);
        }
        await reloading;
        output.WriteLine($"Sales saved during the load: {saves.Count}; max {saves.DefaultIfEmpty().Max():N1} ms, mean {saves.DefaultIfEmpty().Average():N1} ms");

        Assert.True(peak - baseline < 1024L * 1024 * 1024, "peak managed memory must stay well under 1 GB");
        Assert.NotEmpty(saves);
        Assert.True(saves.Max() < 100, $"a sale save during a load took {saves.Max():N1} ms");
    }

    private static readonly string[] Cashiers = ["simran", "ali", "bibek", "sajjad", "ramesh", "joseph"];

    private static Receipt Bill(int n, DateTimeOffset at, Random rnd)
    {
        var kind = n % 100 < 3 ? ReceiptKind.Return : ReceiptKind.Sale;
        var sign = kind == ReceiptKind.Return ? -1m : 1m;
        var lines = new List<ReceiptLine>();
        var count = rnd.Next(1, 6);                                       // 1..5, about 3 on average
        for (var i = 0; i < count; i++)
        {
            var item = rnd.Next(3000);
            var qty = sign * rnd.Next(1, 4);
            var rate = Math.Round(1m + item % 97 * 0.37m, 2);
            lines.Add(new ReceiptLine(i + 1, $"ITEM{item:00000}", $"Item number {item} 1KG PACK", $"62900{item:0000000}", "PCS", 1m, qty, rate,
                rate, qty * rate, item % 10 == 0 ? "PRLE-0001" : null, "UAE VAT 5%", false, null));
        }
        var grand = lines.Sum(l => l.Amount);
        var cashier = Cashiers[n % Cashiers.Length];
        var pay = n % 100;
        bool credit = pay is >= 3 and < 7;
        ReceiptPayment[] payments = credit ? []
            : pay < 60 ? [new ReceiptPayment("Cash Counter 2", grand + (kind == ReceiptKind.Sale ? 5m : 0m))]
            : pay < 90 ? [new ReceiptPayment("Credit Card", grand)]
            : [new ReceiptPayment("Credit Card", Math.Round(grand / 2, 2)), new ReceiptPayment("Cash Counter 2", grand - Math.Round(grand / 2, 2) + 1m)];
        var change = credit || pay >= 60 && pay < 90 || kind == ReceiptKind.Return ? 0m : pay < 60 ? 5m : 1m;
        return new Receipt($"TILL2-{at:yyyyMMddHHmmss}-{n:000000}", kind, kind == ReceiptKind.Return ? "TILL2-ORIG" : null,
            $"TILL2-SHIFT-{at.AddHours(-(at.Hour < 15 ? at.Hour - 8 : at.Hour - 15)):yyyyMMddHH}", cashier, at, lines,
            grand, Math.Round(grand / 1.05m, 2), grand - Math.Round(grand / 1.05m, 2), grand, true, grand, 0m, payments, change,
            pay < 60 ? 0.02m : 0m, kind == ReceiptKind.Return ? "sup" : null)
        {
            CashierName = char.ToUpperInvariant(cashier[0]) + cashier[1..],
            CashierUser = $"{cashier}@shop.local",
            CounterName = n % 2 == 0 ? "Counter 2" : "Test Counter",
            PosProfile = "Al Ain Counter 2",
            Warehouse = "Stores - AAML",
            IsCredit = credit,
            Customer = credit ? $"CUST-{n % 40:000}" : null,
            CustomerName = credit ? $"Customer {n % 40}" : null,
            Reason = kind == ReceiptKind.Return ? "Damaged" : null,
            IsDelivery = n % 200 == 7,
        };
    }

    /// <summary>The bills go in through one transaction in the receipt table's own format (the same JSON settings as ReceiptStore;
    /// 250,000 separate saves would take far longer than the test); shifts, deliveries and approvals through their stores.</summary>
    private void Seed()
    {
        var end = f.Clock.Now;
        var first = new DateTimeOffset(end.Date.AddDays(-(Days - 1)), Uae);
        var rnd = new Random(42);
        var perDay = (double)Bills / Days;
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = f.Temp.Path, Pooling = false }.ToString()))
        {
            c.Open();
            using var tx = c.BeginTransaction();
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO receipt (client_id, kind, return_against, shift_client_id, created_at, json, sync_status, erp_name)
                VALUES (@id, @k, @ra, @s, @at, @j, 'Synced', @n)
                """;
            var id = cmd.Parameters.Add("@id", SqliteType.Text);
            var k = cmd.Parameters.Add("@k", SqliteType.Text);
            var ra = cmd.Parameters.Add("@ra", SqliteType.Text);
            var s = cmd.Parameters.Add("@s", SqliteType.Text);
            var at = cmd.Parameters.Add("@at", SqliteType.Text);
            var j = cmd.Parameters.Add("@j", SqliteType.Text);
            var name = cmd.Parameters.Add("@n", SqliteType.Text);
            for (var n = 0; n < Bills; n++)
            {
                var day = (int)(n / perDay);
                var when = first.AddDays(day).AddHours(8).AddSeconds((n - day * perDay) / perDay * 14 * 3600);
                var bill = Bill(n, when, rnd);
                id.Value = bill.ClientId;
                k.Value = bill.Kind.ToString();
                ra.Value = (object?)bill.ReturnAgainst ?? DBNull.Value;
                s.Value = bill.ShiftClientId;
                at.Value = bill.CreatedAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
                j.Value = JsonSerializer.Serialize(bill, Json);
                name.Value = $"ACC-PSINV-{n:000000}";
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }

        // Two shifts a day, closed; the last one still open.
        for (var day = 0; day < Days; day++)
        {
            foreach (var hour in new[] { 8, 15 })
            {
                var opened = first.AddDays(day).AddHours(hour - 1);
                var shiftId = $"TILL2-SHIFT-{opened.AddHours(1):yyyyMMddHH}";
                f.Ctx.Shifts.Open(new ShiftOpening(shiftId, "simran", "Al Ain Counter 2", opened, [new ReceiptPayment("Cash Counter 2", 200m)])
                {
                    CounterName = "Counter 2",
                    CashierName = "Simran",
                });
                if (hour == 15 && day == Days - 1) continue;
                f.Ctx.Shifts.Close(new ShiftClosing(shiftId, opened.AddHours(7), [new ShiftModeSummary("Cash Counter 2", 200m, 4000m, 3999m, -1m)],
                    340, 9, 3800m, 3619m, 181m) { ClosedBy = "sup", ClosedByName = "Supervisor" });
            }
            // A few deliveries and approvals a day.
            for (var i = 0; i < 5; i++)
            {
                var when = first.AddDays(day).AddHours(10 + i);
                var bill = Bill(1_000_000 + day * 10 + i, when, rnd) with { Payments = [], Change = 0m };
                f.Ctx.Deliveries.Add(new Delivery($"TILL2-DEL-{day:000}-{i}", DeliveryStatus.Open, when, bill.ShiftClientId, "simran", "Simran",
                    "Counter 2", bill with { IsDelivery = true }, bill.GrandTotal, 0m));
                if (i < 2) f.Ctx.Deliveries.Cancel($"TILL2-DEL-{day:000}-{i}", when.AddHours(1), "sup", "Refused");
                f.Ctx.Approvals.Add(new ApprovalRecord($"A-{day}-{i}", ApprovalAction.LineVoid, "simran", "sup", bill.ShiftClientId, null, "ITEM00001",
                    3.5m, "Wrong item", when));
            }
        }
    }

    private sealed class NoExport : TillPOS.Core.Reports.IReportExporter
    {
        public static readonly NoExport Instance = new();
        public string Save(TillPOS.Core.Reports.ReportExport export, string folder) => throw new NotSupportedException();
    }
}
