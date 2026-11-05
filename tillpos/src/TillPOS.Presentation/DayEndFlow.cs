using System.Globalization;
using System.Text.Json;
using TillPOS.Core.Catalog;
using TillPOS.Core.Sales;
using TillPOS.Core.Security;
using TillPOS.Core.Shifts;
using TillPOS.Sync.Upload;

namespace TillPOS.Presentation;

/// <summary>The Day End button on the login screen: a supervisor closes any shift still open on this till (the normal blind
/// count, whoever opened it), then the Day End (Z) report prints over every shift since the last one. With nothing new it offers
/// a copy of the last report. The report stays on the till: ERPNext keeps getting one closing per shift.</summary>
public sealed class DayEndFlow(TillContext ctx, SessionState session, Func<object> newLogin)
{
    public async Task RunAsync()
    {
        var gate = new SupervisorGate(ctx, new SessionState());
        if (await gate.ApproveBySupervisorAsync(ApprovalAction.SettingsChange, "Day End report") is not { } supervisor) return;
        try
        {
            if (ctx.Shifts.Current() is { } open) CloseFirst(open, supervisor);
            else Finish(supervisor);
        }
        catch (Exception ex)
        {
            ctx.Dialogs.Info($"Could not start the Day End: {ex.Message}");
        }
    }

    private void CloseFirst(ShiftOpening open, Cashier supervisor)
    {
        // The same rule as Close shift: no bill may be left behind on a closed shift.
        var held = ctx.Held.List().Count;
        if (held > 0)
        {
            ctx.Dialogs.Info($"{held.ToString(CultureInfo.InvariantCulture)} bill(s) are on hold. Log in, recall or delete them, then run the Day End.");
            return;
        }
        if (HasUnfinishedBill())
        {
            ctx.Dialogs.Info("There is an unfinished bill on this till. Log in, finish or void it, then run the Day End.");
            return;
        }

        session.Cashier = supervisor;
        session.Shift = open;
        session.Counter = ctx.CounterOf(session);
        ctx.Navigator.Show(new CloseShiftViewModel(ctx, session, new SupervisorGate(ctx, session),
            back: () =>
            {
                session.Cashier = null;
                session.Shift = null;
                session.Counter = null;
                ctx.Navigator.Show(newLogin());
            },
            done: () =>
            {
                Finish(supervisor);
                ctx.Navigator.Show(newLogin());
            })
        { BackLabel = "Back (Esc)" });
    }

    private bool HasUnfinishedBill()
    {
        if (ctx.Kv.GetValue(SaleViewModel.AutosaveKey) is not { Length: > 0 } json) return false;
        try
        {
            return JsonSerializer.Deserialize<List<HeldLine>>(json) is { Count: > 0 };
        }
        catch (JsonException)
        {
            return false;   // the sale screen sets a damaged autosave aside when it next opens
        }
    }

    private void Finish(Cashier supervisor)
    {
        try
        {
            var waiting = ctx.DayEnds.ShiftsToReport();
            if (waiting.Count == 0)
            {
                OfferCopy();
                return;
            }

            var data = Build(waiting);
            if (DayEndReport.EarlierDate(data, ErpFormat.ErpOffset) is { } earlier && !ctx.Dialogs.Confirm("Day End was missed",
                    $"This report goes back to {earlier.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}, so it covers more than one day. Print it for all of them?"))
                return;

            var record = ctx.DayEnds.Record(ctx.Clock.Now, supervisor.Name, data);
            Print(record, copy: false);
        }
        catch (Exception ex)
        {
            ctx.Dialogs.Info($"Could not make the Day End report: {ex.Message}");
        }
    }

    private void OfferCopy()
    {
        if (ctx.DayEnds.Latest() is not { } last)
        {
            ctx.Dialogs.Info("No shift has closed yet, so there is nothing for a Day End report.");
            return;
        }
        var when = last.RanAt.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
        if (ctx.Dialogs.Confirm("Nothing new", $"No shift has closed since the last Day End ({when}). Print a copy of it?")) Print(last, copy: true);
    }

    private void Print(TillPOS.Data.DayEndRecord record, bool copy)
    {
        try
        {
            ctx.Output.PrintDayEnd(record.Data, record.RunBy, record.RanAt, copy);
        }
        catch (Exception ex)
        {
            ctx.Dialogs.Info($"The Day End is saved, but it did not print ({ex.Message}). Press Day End again for a copy.");
        }
    }

    private DayEndReportData Build(IReadOnlyList<(ShiftOpening Opening, ShiftClosing Closing)> waiting)
    {
        var shifts = new List<ShiftForDayEnd>();
        foreach (var (opening, closing) in waiting)
        {
            var counter = CounterSettings.ForShift(ctx.Counters, opening);
            var sale = ctx.NewSaleContextFor(counter.PosProfile);
            var receipts = ctx.Receipts.ByShift(opening.ClientId);
            var details = ShiftReport.Build(opening, closing, receipts, ctx.Approvals.ByShift(opening.ClientId), ctx.Shifts.Events(opening.ClientId),
                counter.CashMode, code => Departments.Of(sale.Catalog, code), sale.Money);
            var paid = receipts.Where(r => r.IsDelivery && r.Kind == ReceiptKind.Sale).ToList();
            shifts.Add(new ShiftForDayEnd(opening, closing, details, paid.Count, paid.Sum(r => r.GrandTotal)));
        }
        var stillOut = ctx.Deliveries.Open();
        var money = ctx.NewSaleContextFor(CounterSettings.ForShift(ctx.Counters, waiting[0].Opening).PosProfile).Money;
        return DayEndReport.Combine(shifts, stillOut.Count, stillOut.Sum(d => d.CardToCollect), money);
    }
}
