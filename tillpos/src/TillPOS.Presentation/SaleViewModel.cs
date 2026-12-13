using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TillPOS.Core.Catalog;
using TillPOS.Core.Money;
using TillPOS.Core.Payments;
using TillPOS.Core.Sales;
using TillPOS.Core.Security;
using TillPOS.Core.Shifts;
using TillPOS.Data;

namespace TillPOS.Presentation;

/// <summary>A bill line as shown. On an offer, Price is the normal price and Offer the offer price the line is charged at
/// (Amount = Qty × Offer); without one, Price is the price charged and Offer is blank.</summary>
public sealed record SaleLine(Guid Id, int No, string Name, string? Barcode, string Qty, string Price, string Offer, string Amount, bool FromScaleLabel)
{
    /// <summary>The unit price the line is charged at (Amount = Qty × this): the offer price, else the price.</summary>
    public string ChargedPrice => string.IsNullOrEmpty(Offer) ? Price : Offer;

    /// <summary>"was 20.75" beside a charged offer price (payment and delivery lines), blank without an offer.</summary>
    public string WasText => string.IsNullOrEmpty(Offer) ? "" : "was " + Price;

    /// <summary>The Price and Offer columns of a cart line: the normal price and the offer price when the line is charged
    /// below its price list rate. Decided from the prices alone, so lines restored at stored prices (a delivery being paid)
    /// show their offer too; a live line without a rule is always charged its price list rate.</summary>
    public static (string Price, string Offer) PriceColumns(CartLine l) =>
        l.Rate < l.PriceListRate
            ? (Format.Money(l.PriceListRate), Format.Money(l.Rate))
            : (Format.Money(l.Rate), "");
}

/// <summary>The main sale screen. Removing a line, lowering a quantity and voiding the bill need a supervisor.
/// The cart is saved after every change and restored on start (power cut / crash).</summary>
public sealed class SaleViewModel : ObservableObject, IPaymentHost
{
    public const string AutosaveKey = "current_cart";
    /// <summary>The kv key holding the unfinished bill's customer (JSON), saved with <see cref="AutosaveKey"/>; "" = none.</summary>
    public const string AutosaveCustomerKey = "current_customer";
    /// <summary>The kv key holding the last completed bill as "{client id}|{1 or 0}" (Ctrl+P reprints it, also after a
    /// restart). The flag is 1 once that bill has printed successfully, so a later print is a "*** COPY ***". One value, so
    /// the id and its flag are always written together.</summary>
    public const string LastReceiptKey = "last_receipt";
    /// <summary>The older, separate printed flag ("1"/"0"), read only when <see cref="LastReceiptKey"/> holds a bare id.</summary>
    public const string LastReceiptPrintedKey = "last_receipt_printed";
    public const int MaxHeld = 20;
    private const decimal MaxQty = 999m;
    private readonly TillContext ctx;
    private readonly SessionState session;
    private readonly SupervisorGate gate;
    private readonly Func<SaleViewModel, TenderKind, object> newPayment;
    private readonly Func<object> newLogin;
    private readonly SaleContext saleContext;
    private SaleLine? selectedLine;
    private string scanText = "";
    private string searchText = "";
    private string itemCount = "0";
    private string subtotal = "0.00";
    private string discount = "0.00";
    private string vat = "0.00";
    private string total = "0.00";
    private string message = "";
    private bool messageIsError;
    private int heldCount;
    private int deliveryCount;

    /// <param name="newLogin">The login screen, shown after Log out and after the shift is closed.</param>
    public SaleViewModel(TillContext ctx, SessionState session, SupervisorGate gate, Func<SaleViewModel, TenderKind, object> newPayment,
        Func<object> newLogin)
    {
        this.ctx = ctx;
        this.session = session;
        this.gate = gate;
        this.newPayment = newPayment;
        this.newLogin = newLogin;
        saleContext = ctx.SaleContextFor(session);
        Cart = new Cart(saleContext);

        ScanEnteredCommand = new RelayCommand(() => { var code = ScanText.Trim(); ScanText = ""; if (code.Length > 0) Scan(code); });
        AddFromSearchCommand = new RelayCommand<string>(code => { if (code is not null) AddFromSearch(code); });
        IncrementCommand = new RelayCommand<Guid>(Increment);
        DecrementCommand = new AsyncRelayCommand<Guid>(DecrementAsync);
        RemoveCommand = new AsyncRelayCommand<Guid>(RemoveLineAsync);
        RemoveSelectedCommand = new AsyncRelayCommand(() => SelectedLine is { } l ? RemoveLineAsync(l.Id) : Task.CompletedTask);
        RemoveLastCommand = new AsyncRelayCommand(() => Cart.Lines.Count > 0 ? RemoveLineAsync(Cart.Lines[^1].Id) : Task.CompletedTask);
        SetQtySelectedCommand = new AsyncRelayCommand(() => SelectedLine is { } l ? SetQtyAsync(l.Id) : Task.CompletedTask);
        VoidBillCommand = new AsyncRelayCommand(VoidBillAsync);
        PayCashCommand = new RelayCommand(() => Pay(TenderKind.Cash));
        PayCardCommand = new RelayCommand(() => Pay(TenderKind.Card));
        PriceCheckCommand = new RelayCommand(PriceCheck);
        HoldCommand = new RelayCommand(Hold);
        RecallCommand = new RelayCommand(Recall);
        ReprintLastCommand = new RelayCommand(ReprintLast);
        TodaysBillsCommand = new RelayCommand(() => ctx.Dialogs.ShowTodaysBills(new TodaysBillsViewModel(ctx, session)));
        CustomerCommand = new RelayCommand(ChooseCustomer);
        DetachCustomerCommand = new RelayCommand(() =>
        {
            if (Cart.Customer is null) return;
            Cart.Detach();
            Changed();
            Info("Customer taken off the bill");
        });
        ReturnCommand = new RelayCommand(Return);
        CloseShiftCommand = new RelayCommand(CloseShift);
        LogOutCommand = new RelayCommand(LogOut);
        UpdatePricesCommand = new AsyncRelayCommand(UpdatePricesAsync);
        MakeDeliveryCommand = new RelayCommand(MakeDelivery);
        OpenDeliveriesCommand = new RelayCommand(() => OpenDeliveries());
        ReportsCommand = new AsyncRelayCommand(() => ReportsViewModel.OpenAsync(ctx, session));

        RestoreAutosave();
        Refresh();
        RefreshHeldCount();
        RefreshDeliveryCount();
    }

    public Cart Cart { get; }
    public MoneySettings Money => saleContext.Money;
    public ObservableCollection<SaleLine> Lines { get; } = [];
    public ObservableCollection<Item> SearchResults { get; } = [];
    public SaleLine? SelectedLine { get => selectedLine; set => SetProperty(ref selectedLine, value); }
    public string ScanText { get => scanText; set => SetProperty(ref scanText, value); }
    public string ItemCount { get => itemCount; private set => SetProperty(ref itemCount, value); }
    /// <summary>The bill at normal prices, before offers (then Offers &amp; discounts, VAT, TOTAL).</summary>
    public string Subtotal { get => subtotal; private set => SetProperty(ref subtotal, value); }
    public string Discount { get => discount; private set => SetProperty(ref discount, value); }
    public string Vat { get => vat; private set => SetProperty(ref vat, value); }
    public string Total { get => total; private set => SetProperty(ref total, value); }
    public string Message { get => message; private set => SetProperty(ref message, value); }
    public bool MessageIsError { get => messageIsError; private set => SetProperty(ref messageIsError, value); }
    /// <summary>Deliveries not paid yet (for the "Deliveries (n)" badge).</summary>
    public int DeliveryCount { get => deliveryCount; private set => SetProperty(ref deliveryCount, value); }
    public RelayCommand MakeDeliveryCommand { get; }
    public RelayCommand OpenDeliveriesCommand { get; }

    /// <summary>Reports (supervisor PIN each time): opens the separate Reports window; the bill on screen is not touched.</summary>
    public AsyncRelayCommand ReportsCommand { get; }
    /// <summary>Bills on hold (for the "Recall (n)" badge).</summary>
    public int HeldCount { get => heldCount; private set => SetProperty(ref heldCount, value); }

    public string SearchText
    {
        get => searchText;
        set
        {
            if (!SetProperty(ref searchText, value)) return;
            SearchResults.Clear();
            if (value.Trim().Length >= 2)
                foreach (var item in ctx.Search(value.Trim())) SearchResults.Add(item);
        }
    }

    public RelayCommand ScanEnteredCommand { get; }
    public RelayCommand<string> AddFromSearchCommand { get; }
    public RelayCommand<Guid> IncrementCommand { get; }
    public AsyncRelayCommand<Guid> DecrementCommand { get; }
    public AsyncRelayCommand<Guid> RemoveCommand { get; }
    public AsyncRelayCommand RemoveSelectedCommand { get; }
    public AsyncRelayCommand RemoveLastCommand { get; }
    public AsyncRelayCommand SetQtySelectedCommand { get; }
    public AsyncRelayCommand VoidBillCommand { get; }
    public RelayCommand PayCashCommand { get; }
    public RelayCommand PayCardCommand { get; }
    public RelayCommand PriceCheckCommand { get; }
    public RelayCommand HoldCommand { get; }
    public RelayCommand RecallCommand { get; }
    public RelayCommand ReprintLastCommand { get; }
    /// <summary>Ctrl+B: today's bills on this till, to view or reprint a copy. Open any time; it does not touch the current bill.</summary>
    public RelayCommand TodaysBillsCommand { get; }
    /// <summary>F1: find a customer (name, phone, member card) and put them on the bill.</summary>
    public RelayCommand CustomerCommand { get; }
    public RelayCommand DetachCustomerCommand { get; }

    /// <summary>The bill's customer (empty = the counter's default customer).</summary>
    public string CustomerName { get => customerName; private set => SetProperty(ref customerName, value); }
    public bool HasCustomer { get => hasCustomer; private set => SetProperty(ref hasCustomer, value); }
    /// <summary>The customer's name, or "Walk-in customer" for the counter's default customer.</summary>
    public string CustomerLabel => HasCustomer ? CustomerName : "Walk-in customer";
    private string customerName = "";
    private bool hasCustomer;

    private void ChooseCustomer()
    {
        if (ctx.Dialogs.ShowCustomer(new CustomerViewModel(ctx, session)) is { } customer) AttachCustomer(customer);
    }

    private void AttachCustomer(TillPOS.Core.Customers.TillCustomer customer)
    {
        Cart.Attach(customer);
        Changed();
        Info($"Customer: {customer.Name}");
    }

    /// <summary>The loyalty app's member card scanned on the bill: its customer goes on the bill.</summary>
    private void ScanMemberCard(string code)
    {
        TillPOS.Core.Customers.TillCustomer? customer = null;
        try
        {
            customer = ctx.Customers?.FindByMemberNo(code);
        }
        catch (Exception)
        {
            // treated as not found
        }
        if (customer is null) { Error($"Member card {code.Trim().ToUpperInvariant()} not found — search the customer with F1"); return; }
        AttachCustomer(customer);
    }
    public RelayCommand ReturnCommand { get; }
    public RelayCommand CloseShiftCommand { get; }
    public RelayCommand LogOutCommand { get; }
    public AsyncRelayCommand UpdatePricesCommand { get; }

    public void Scan(string code)
    {
        if (TillPOS.Core.Customers.CustomerCodes.IsMemberCode(code)) { ScanMemberCard(code); return; }
        if (ClientIds.IsTillId(code) && OpenDeliverySlip(code)) return;
        Added(Cart.AddBarcode(code), code);
        Changed();
    }

    public void AddFromSearch(string itemCode)
    {
        Added(Cart.AddItem(itemCode), itemCode);
        SearchText = "";
        Changed();
    }

    /// <summary>The add's message, and the line just added (or whose quantity a re-scan raised) to the top, selected.</summary>
    private void Added(AddResult result, string code)
    {
        Feedback(result, code);
        if (result is { Outcome: AddOutcome.Added, Line: { } line }) ShowOnTop(line.Id);
    }

    public void Increment(Guid id)
    {
        if (Find(id) is null) return;
        try
        {
            Cart.Increment(id);
            ShowOnTop(id);
            Changed();
        }
        catch (InvalidOperationException ex)
        {
            Error(ex.Message);
        }
    }

    public async Task DecrementAsync(Guid id)
    {
        if (Find(id) is not { } line) return;
        if (line.FromScaleLabel) { Error("Lines from a scale label take their quantity from the label."); return; }
        if (line.Qty <= 1m) return;
        if (await gate.ApproveAsync(ApprovalAction.LineVoid, $"Reduce {line.Item.ItemName}", null, line.Item.ItemCode, line.Rate) is null) return;
        Cart.Decrement(id);
        ShowOnTop(id);
        Changed();
    }

    public async Task SetQtyAsync(Guid id)
    {
        if (Find(id) is not { } line) return;
        if (line.FromScaleLabel) { Error("Lines from a scale label take their quantity from the label."); return; }
        var qty = await ctx.Dialogs.AskNumberAsync("Quantity", line.Item.ItemName);
        if (qty is not { } newQty || newQty <= 0m) return;
        if (newQty > MaxQty) { Error("Quantity must be 999 or less."); return; }
        if (newQty != decimal.Truncate(newQty) && !saleContext.WeightUoms.Contains(line.Uom)) { Error("This item is sold in whole units."); return; }
        if (newQty < line.Qty &&
            await gate.ApproveAsync(ApprovalAction.LineVoid, $"Lower {line.Item.ItemName} to {newQty.ToString(CultureInfo.InvariantCulture)}",
                null, line.Item.ItemCode, (line.Qty - newQty) * line.Rate) is null)
            return;
        Cart.SetQty(id, newQty);
        ShowOnTop(id);
        Changed();
    }

    public async Task RemoveLineAsync(Guid id)
    {
        if (Find(id) is not { } line) return;
        if (await gate.ApproveAsync(ApprovalAction.LineVoid, $"Remove {line.Item.ItemName}", null, line.Item.ItemCode, line.Qty * line.Rate) is null)
            return;
        Cart.Remove(id);
        Changed();
    }

    public async Task VoidBillAsync()
    {
        if (Cart.Lines.Count == 0) return;
        if (await gate.ApproveAsync(ApprovalAction.BillVoid, "Void the whole bill", null, null, Cart.Totals().GrandTotal) is null) return;
        Cart.Clear();
        Changed();
        Info("Bill voided.");
    }

    public void Pay(TenderKind kind)
    {
        if (Cart.Lines.Count == 0) { Error("Scan an item first."); return; }
        ctx.Navigator.Show(newPayment(this, kind));
    }

    /// <summary>F4: shows the price check; its "Add to bill" adds the item through the normal scan / search path.</summary>
    public void PriceCheck()
    {
        var pick = ctx.Dialogs.ShowPriceCheck(new PriceCheckViewModel(ctx, ctx.CounterOf(session).PosProfile));
        if (pick is null) return;
        if (pick.IsItemCode) AddFromSearch(pick.Code);
        else Scan(pick.Code);
    }

    /// <summary>F5: parks the bill (at most <see cref="MaxHeld"/>) and starts an empty one.</summary>
    public void Hold()
    {
        if (Cart.Lines.Count == 0) { Error("The bill is empty — nothing to hold."); return; }
        try
        {
            if (ctx.Held.List().Count >= MaxHeld)
            {
                Error($"{MaxHeld} bills are already on hold — recall or delete one first");
                return;
            }
            var now = ctx.Clock.Now;
            var label = $"{now.ToString("HH:mm", CultureInfo.InvariantCulture)} · {session.Cashier?.Name ?? ""} · " +
                $"{Cart.Lines.Count.ToString(CultureInfo.InvariantCulture)} items · {Format.Money(Cart.Totals().GrandTotal)}";
            ctx.Held.Hold(Cart, label, now);
        }
        catch (Exception ex)
        {
            Error($"Could not hold the bill: {ex.Message}");
            return;
        }
        LogShiftEvent(ShiftEventKind.Hold);
        Info("Bill put on hold");
        Changed();                                    // the cart is empty now: saves "[]" as the autosave
        RefreshHeldCount();
    }

    /// <summary>F7: recalls a held bill onto an empty bill (never onto, or merged with, the current one). Lines are re-priced.
    /// The bill is restored and saved as the autosave before it is removed from the held bills, so a failure at any step
    /// leaves it on hold (or, at worst, both on hold and on the screen) — never lost.</summary>
    public void Recall()
    {
        if (Cart.Lines.Count > 0) { Error("Finish or hold the current bill first"); return; }
        RefreshHeldCount();
        if (HeldCount == 0) { Info("No bills on hold"); return; }

        var id = ctx.Dialogs.ShowHeldBills(new HeldBillsViewModel(ctx, session, gate));
        RefreshHeldCount();                           // a held bill may have been deleted in the dialog
        if (id is null) return;
        if (Cart.Lines.Count > 0) { Error("Finish or hold the current bill first"); return; }

        HeldCart? held;
        try
        {
            held = ctx.Held.List().FirstOrDefault(h => h.Id == id);
        }
        catch (Exception ex)
        {
            Error($"Could not recall the bill: {ex.Message}");
            return;
        }
        if (held is null) { Error("That bill was already recalled"); RefreshHeldCount(); return; }

        IReadOnlyList<(HeldLine Line, AddOutcome Outcome)> failed;
        try
        {
            failed = Cart.Restore(held.Lines);
            if (held.Customer is { } customer) Cart.Attach(customer);
        }
        catch (Exception)
        {
            RecallFailed();
            return;
        }
        Refresh();
        if (!SaveAutosave()) { RecallFailed(); return; }

        HeldCart? taken;
        try
        {
            taken = ctx.Held.Take(id);
        }
        catch (Exception)
        {
            RecallFailed();
            return;
        }
        if (taken is not null) LogShiftEvent(ShiftEventKind.Recall);
        if (taken is null) Error("That bill was already recalled elsewhere — check the items");
        else if (failed.Count > 0) Error($"{failed.Count.ToString(CultureInfo.InvariantCulture)} item(s) on the held bill can no longer be sold");
        else Info("Bill recalled");
        RefreshHeldCount();
    }

    /// <summary>Ctrl+P: prints the last completed bill (a sale or a credit note) again, marked "*** COPY ***" once it has printed
    /// before, and never opens the drawer. The receipt is always shown on screen as well (marked COPY likewise, with the printer
    /// problem if the print failed), also when the invoice popup is off: without a printer the copy only goes to a file, so the
    /// popup is the visible proof. Its "Print again" prints another copy; a barcode scanned on it goes on the next bill.</summary>
    public void ReprintLast()
    {
        Receipt? receipt;
        bool printed;
        try
        {
            (var id, printed) = ReadLastReceipt();
            receipt = string.IsNullOrEmpty(id) ? null : ctx.Receipts.Get(id);
        }
        catch (Exception ex)
        {
            Error($"Could not load the last receipt: {ex.Message}");
            return;
        }
        if (receipt is null) { Info("No receipt to reprint yet"); return; }
        var copy = printed;
        string? printError = null;
        try
        {
            ctx.Output.Print(receipt, openDrawer: false, copy: copy);
            WriteLastReceipt(ctx.Kv, receipt.ClientId, printed: true);
            if (copy) LogShiftEvent(ShiftEventKind.Reprint);
            Info($"Reprinted {receipt.ClientId}");
        }
        catch (Exception ex)
        {
            printError = ex.Message;
            Error($"Reprint of {receipt.ClientId} failed: {ex.Message}");
        }

        // "Print again" prints exactly what the popup shows: marked COPY when (and only when) its title says "(copy)".
        var code = ctx.Dialogs.ShowReceipt(receipt, printError, () =>
        {
            try
            {
                ctx.Output.Print(receipt, openDrawer: false, copy: copy);
                WriteLastReceipt(ctx.Kv, receipt.ClientId, printed: true);
                if (copy) LogShiftEvent(ShiftEventKind.Reprint);
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }, copy: copy, reprinted: true);
        if (!string.IsNullOrWhiteSpace(code)) Scan(code.Trim());
    }

    /// <summary>F6: the Returns screen, only on an empty bill. Esc there comes back to this bill screen; a finished refund comes
    /// back with its message.</summary>
    public void Return()
    {
        if (Cart.Lines.Count > 0) { Error("Finish, hold or void the current bill first"); return; }
        ctx.Navigator.Show(new ReturnViewModel(ctx, session, gate, back: () => ctx.Navigator.Show(this), done: ReturnCompleted));
    }

    /// <summary>Called by the Returns screen after the credit note was saved, printed and its popup closed. A barcode scanned
    /// to close the popup goes on the next bill.</summary>
    public void ReturnCompleted(ReturnDone result)
    {
        ctx.Navigator.Show(this);
        if (result.IsError) Error(result.Message);
        else Info(result.Message);
        if (result.ScannedCode is { } code) Scan(code);
    }

    /// <summary>Starts closing the shift (blind count). Refused while the bill has lines or bills are on hold, so no bill is
    /// left behind on a closed shift.</summary>
    public void CloseShift()
    {
        if (Cart.Lines.Count > 0) { Error("Finish, hold or void the current bill first"); return; }
        int held;
        try
        {
            held = ctx.Held.List().Count;
        }
        catch (Exception ex)
        {
            Error($"Could not check the bills on hold: {ex.Message}");
            return;
        }
        HeldCount = held;
        if (held > 0)
        {
            Error($"{held.ToString(CultureInfo.InvariantCulture)} bill(s) are on hold — recall or delete them before closing the shift");
            return;
        }
        ctx.Navigator.Show(new CloseShiftViewModel(ctx, session, gate,
            back: () => ctx.Navigator.Show(this), done: () => ctx.Navigator.Show(newLogin())));
    }

    /// <summary>Logs the cashier out; the shift stays open for the next cashier.</summary>
    public void LogOut()
    {
        if (Cart.Lines.Count > 0) { Error("Finish, hold or void the current bill first"); return; }
        session.Cashier = null;
        ctx.Navigator.Show(newLogin());
    }

    /// <summary>Counts a hold or recall for the shift report; a failure to log never stops the sale.</summary>
    private void LogShiftEvent(ShiftEventKind kind)
    {
        if (session.Shift is not { } shift) return;
        try
        {
            ctx.Shifts.LogEvent(new ShiftEvent(shift.ClientId, kind, session.Cashier?.Name ?? "", ctx.Clock.Now));
        }
        catch (Exception)
        {
            // Only the report's count is affected.
        }
    }

    /// <summary>The recall could not finish: the held bill was never removed, so the screen is emptied again (autosave "[]").</summary>
    private void RecallFailed()
    {
        Cart.Clear();
        Changed();
        Error("Could not recall the bill — it is still on hold");
        RefreshHeldCount();
    }

    /// <summary>The last bill's id and whether it has already printed once (throws if the kv store fails). A bare id is the
    /// older two-key format: its flag is the separate <see cref="LastReceiptPrintedKey"/>, and unknown counts as not printed
    /// (no COPY mark).</summary>
    private (string? Id, bool Printed) ReadLastReceipt()
    {
        var value = ctx.Kv.GetValue(LastReceiptKey);
        if (string.IsNullOrEmpty(value)) return (null, false);
        var bar = value.LastIndexOf('|');
        if (bar >= 0) return (value[..bar], value[(bar + 1)..] == "1");
        try
        {
            return (value, ctx.Kv.GetValue(LastReceiptPrintedKey) == "1");
        }
        catch (Exception)
        {
            return (value, false);
        }
    }

    /// <summary>Records the last bill (a sale or a credit note) and its printed flag in one write. A failure only means Ctrl+P
    /// misses this bill (or marks a COPY differently), never the sale.</summary>
    internal static void WriteLastReceipt(CatalogStore kv, string id, bool printed)
    {
        try
        {
            kv.SetValue(LastReceiptKey, $"{id}|{(printed ? "1" : "0")}");
        }
        catch (Exception)
        {
            // The bill is saved; only "reprint last" is affected.
        }
    }

    /// <summary>New prices arrived from ERPNext: the open bill is priced again (its quantities stay) and the screen says which
    /// lines changed. Nothing happens on an empty bill or when no line's price changed.</summary>
    public IReadOnlyList<PriceChange> PricesChanged()
    {
        if (Cart.Lines.Count == 0) return [];
        IReadOnlyList<PriceChange> changes;
        try
        {
            changes = Cart.Reprice();
        }
        catch (Exception ex)
        {
            Error($"Could not apply the new prices ({ex.Message})");
            return [];
        }
        if (changes.Count == 0) return changes;
        Changed();
        Info("Price updated: " + string.Join("; ", changes.Select(c =>
            $"{c.ItemName} {Format.Money(c.OldRate)} → {Format.Money(c.NewRate)} /{c.Uom}")));
        return changes;
    }

    /// <summary>F10: fetches the prices changed in ERPNext now and re-prices the open bill.</summary>
    public async Task UpdatePricesAsync()
    {
        if (ctx.RefreshPrices is null) { Info("Prices come from ERPNext automatically"); return; }
        PriceRefresh result;
        Info("Updating prices…");
        try
        {
            result = await ctx.RefreshPrices();
        }
        catch (Exception ex)
        {
            Error($"Could not update prices ({ex.Message}) – using the last downloaded prices");
            return;
        }
        if (!result.Online)
        {
            Error(result.LastSync is { } at
                ? $"Offline – using prices from {at.ToString("HH:mm", CultureInfo.InvariantCulture)}"
                : "Offline – using the last downloaded prices");
            return;
        }
        if (PricesChanged().Count > 0) return;
        Info(result.ChangedPrices > 0
            ? $"Prices updated: {result.ChangedPrices.ToString(CultureInfo.InvariantCulture)} changed"
            : "Prices are up to date");
    }

    public void ClearAutosave()
    {
        ctx.Kv.SetValue(AutosaveKey, "[]");
        ctx.Kv.SetValue(AutosaveCustomerKey, "");
    }

    IReadOnlyList<SaleLine> IPaymentHost.Lines => Lines;

    public bool PrefillExactCash => false;

    /// <summary>Saves the sale (next bill number) and clears the cart and its autosave.</summary>
    public Receipt Record(PaymentPlan plan, Cashier cashier, ShiftOpening shift)
    {
        var counter = ctx.CounterOf(session);
        var receipt = new SaleRecorder(ctx.Receipts, ctx.TillNumber, counter.Modes, () => ctx.Clock.Now, counter.DisplayName)
            .CompleteSale(Cart, plan, cashier.Id, shift.ClientId, cashier.User, cashier.Name);
        try
        {
            ClearAutosave();
        }
        catch (Exception)
        {
            // The bill is saved and the cart is empty; the next change on the sale screen rewrites the autosave.
        }
        return receipt;
    }

    public void Completed(Receipt receipt, string? printError) => SaleCompleted(receipt, printError);

    public void BackFromPayment() => ctx.Navigator.Show(this);

    /// <summary>A cart's lines in the bill's order, numbered as on the receipt (also the payment screen's list). The sale screen
    /// shows them newest first (<see cref="ScreenOrder"/>).</summary>
    public static IReadOnlyList<SaleLine> LinesOf(Cart cart)
    {
        var totals = cart.Totals();
        return cart.Lines.Select((l, i) =>
        {
            var (price, offer) = SaleLine.PriceColumns(l);
            return new SaleLine(l.Id, i + 1, l.Item.ItemName, l.Barcode,
                l.FromScaleLabel || l.Qty != decimal.Truncate(l.Qty)
                    ? $"{l.Qty.ToString("0.000", CultureInfo.InvariantCulture)} {l.Uom}"
                    : l.Qty.ToString("0", CultureInfo.InvariantCulture),
                price, offer, Format.Money(totals.Lines[i].Amount), l.FromScaleLabel);
        }).ToList();
    }

    /// <summary>Called by the payment screen after the bill was saved (the cart is already empty). Then shows the invoice
    /// popup (when enabled); a barcode scanned while it is open closes it and goes on the next bill.</summary>
    public void SaleCompleted(Receipt receipt, string? printError)
    {
        // The id and its own flag in one write: the previous bill's flag can never mark this one's first print as a copy.
        WriteLastReceipt(ctx.Kv, receipt.ClientId, printed: printError is null);
        Refresh();
        RefreshDeliveryCount();
        if (printError is null && receipt.IsCredit) Info($"Saved {receipt.ClientId} on {receipt.CustomerName ?? receipt.Customer}'s account (not paid). Ask the customer to sign the receipt.");
        else if (printError is null) Info($"Saved {receipt.ClientId}. Change {Format.Money(receipt.Change)}");
        else if (ctx.ShowReceiptPreview) Error($"Saved {receipt.ClientId}, but the printer failed ({printError}). Use Print again on the invoice, or note bill number {receipt.ClientId}.");
        else Error($"Saved {receipt.ClientId}, but the printer failed ({printError}). Reprint it with Ctrl+P, or note bill number {receipt.ClientId}.");
        ctx.Navigator.Show(this);
        if (!ctx.ShowReceiptPreview) return;

        // "Print again" is a COPY only once this bill has printed: the original, or an earlier Print again in this popup.
        var printed = printError is null;
        var code = ctx.Dialogs.ShowReceipt(receipt, printError, () =>
        {
            try
            {
                ctx.Output.Print(receipt, openDrawer: false, copy: printed);
                printed = true;
                WriteLastReceipt(ctx.Kv, receipt.ClientId, printed: true);
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        });
        if (!string.IsNullOrWhiteSpace(code)) Scan(code.Trim());
    }

    private void Feedback(AddResult result, string code)
    {
        var (text, isError) = AddMessage(result, code);
        if (isError) Error(text);
        else Info(text);
    }

    /// <summary>What the cashier is told after scanning or picking an item (shared with the Deliveries screen).</summary>
    internal static (string Text, bool IsError) AddMessage(AddResult result, string code) => result.Outcome switch
    {
        AddOutcome.Added => ($"Added {result.Line!.Item.ItemName}", false),
        AddOutcome.UnknownBarcode => ($"Unknown barcode {code}", true),
        AddOutcome.InvalidScaleLabel => ("Scale label could not be read — scan it again.", true),
        AddOutcome.ItemNotSellable => ("This item cannot be sold.", true),
        AddOutcome.NoPrice => ("No price for this item — call a supervisor.", true),
        AddOutcome.UnsupportedTax => ("Tax setup missing for this item — call a supervisor.", true),
        _ => ($"Cannot add {code} ({result.Outcome}).", true),
    };

    private void Changed()
    {
        Refresh();
        if (!SaveAutosave()) Error("Could not save the unfinished bill — finish this sale normally.");
    }

    /// <summary>Saves the cart as the autosave; false when that failed.</summary>
    private bool SaveAutosave()
    {
        try
        {
            ctx.Kv.SetValue(AutosaveKey, JsonSerializer.Serialize(Cart.Snapshot()));
            ctx.Kv.SetValue(AutosaveCustomerKey, Cart.Customer is null ? "" : JsonSerializer.Serialize(Cart.Customer));
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void RestoreAutosave()
    {
        RestoreCustomer();
        if (ctx.Kv.GetValue(AutosaveKey) is not { } json) return;
        try
        {
            var held = JsonSerializer.Deserialize<List<HeldLine>>(json) ?? [];
            if (held.Count == 0) return;
            var failed = Cart.Restore(held);
            if (failed.Count > 0) Error($"{failed.Count} item(s) from the unfinished bill can no longer be sold.");
            else Info("Unfinished bill restored.");
        }
        catch (Exception)
        {
            ctx.Kv.SetValue("current_cart_bad", json);
            ClearAutosave();
            Cart.Clear();
            Error("The unfinished bill could not be restored.");
        }
    }

    private void RestoreCustomer()
    {
        try
        {
            if (ctx.Kv.GetValue(AutosaveCustomerKey) is { Length: > 0 } json
                && JsonSerializer.Deserialize<TillPOS.Core.Customers.TillCustomer>(json) is { } customer)
                Cart.Attach(customer);
        }
        catch (Exception)
        {
            // The bill restores without its customer.
        }
    }

    /// <summary>Lines the cashier added or changed, newest first: the screen lists them first.</summary>
    private readonly List<Guid> recent = [];
    private Guid? selectNext;

    /// <summary>Puts the line at the top of the screen's list and selects it on the next refresh.</summary>
    private void ShowOnTop(Guid id)
    {
        recent.Remove(id);
        recent.Insert(0, id);
        selectNext = id;
    }

    /// <summary>The screen's order: the most recently added or changed line first, then the other lines newest first. Only the
    /// screen: the cart, the receipt and the invoice keep the order the items were added (the "No" column).</summary>
    private IEnumerable<SaleLine> ScreenOrder(IReadOnlyList<SaleLine> lines)
    {
        recent.RemoveAll(id => lines.All(l => l.Id != id));
        return recent.Select(id => lines.First(l => l.Id == id)).Concat(lines.AsEnumerable().Reverse().Where(l => !recent.Contains(l.Id)));
    }

    private void Refresh()
    {
        var totals = Cart.Totals();
        var selectedId = selectNext ?? SelectedLine?.Id;
        selectNext = null;
        Lines.Clear();
        foreach (var line in ScreenOrder(LinesOf(Cart))) Lines.Add(line);
        SelectedLine = Lines.FirstOrDefault(l => l.Id == selectedId);
        ItemCount = Cart.Lines.Count.ToString(CultureInfo.InvariantCulture);
        Subtotal = Format.Money(Cart.SubtotalBeforeOffers());
        Discount = Format.Money(Cart.DiscountSaved());
        Vat = Format.Money(totals.TotalTaxes);
        Total = Format.Money(totals.GrandTotal);
        CustomerName = Cart.Customer?.Name ?? "";
        HasCustomer = Cart.Customer is not null;
        OnPropertyChanged(nameof(CustomerLabel));
    }

    /// <summary>F9: the bill as a delivery (not paid): saved on the till only, its slip printed, the screen cleared.</summary>
    public void MakeDelivery()
    {
        if (Cart.Lines.Count == 0) { Error("Scan the delivery's items first."); return; }
        if (session.Shift is not { } shift || session.Cashier is not { } cashier) { Error("No open shift — log in again."); return; }
        if (!ctx.Dialogs.Confirm("Delivery", "Make this bill a delivery? It prints a NOT PAID delivery invoice; take the payment " +
                "from Deliveries when the driver is back.")) return;

        Delivery delivery;
        try
        {
            var now = ctx.Clock.Now;
            delivery = Deliveries.Make(Cart, ClientIds.Receipt(ctx.TillNumber, now, ctx.Receipts.NextSequence()), now, shift.ClientId,
                cashier.Id, cashier.Name, ctx.CounterOf(session).DisplayName);
            // The autosave goes first: a crash after the delivery is stored must not restore its items onto the sale screen.
            ClearAutosave();
            try
            {
                ctx.Deliveries.Add(delivery);
            }
            catch
            {
                SaveAutosave();
                throw;
            }
        }
        catch (Exception ex)
        {
            Error($"Could not save the delivery: {ex.Message}");
            return;
        }
        Cart.Clear();
        Changed();
        RefreshDeliveryCount();
        try
        {
            ctx.Output.PrintDelivery(delivery, copy: false);
            Info($"Delivery {delivery.ClientId} saved: collect {Format.Money(delivery.CashToCollect)} cash or {Format.Money(delivery.CardToCollect)} card");
        }
        catch (Exception ex)
        {
            Error($"Delivery {delivery.ClientId} saved, but the slip did not print ({ex.Message}). Reprint it from Deliveries.");
        }
    }

    /// <summary>The Deliveries screen (on an empty bill); <paramref name="select"/> opens that delivery.</summary>
    public void OpenDeliveries(string? select = null)
    {
        if (Cart.Lines.Count > 0) { Error("Finish, hold or void the current bill first"); return; }
        ctx.Navigator.Show(new DeliveriesViewModel(ctx, session, gate, this, select));
    }

    /// <summary>A scanned delivery slip: opens it (true), or explains why not (true); false = not a delivery number.</summary>
    private bool OpenDeliverySlip(string code)
    {
        Delivery? d;
        try
        {
            d = ctx.Deliveries.Get(code);
        }
        catch (Exception)
        {
            return false;
        }
        if (d is null) return false;
        if (d.Status != DeliveryStatus.Open)
        {
            Error($"Delivery {code} is already {(d.Status == DeliveryStatus.Paid ? "paid" : "cancelled")}");
            return true;
        }
        if (Cart.Lines.Count > 0) { Error("Finish, hold or void the current bill first, then scan the delivery slip"); return true; }
        OpenDeliveries(code);
        return true;
    }

    public void RefreshDeliveryCount()
    {
        try
        {
            DeliveryCount = ctx.Deliveries.Open().Count;
        }
        catch (Exception)
        {
            // Keep the last count; the badge is only a hint.
        }
    }

    private void RefreshHeldCount()
    {
        try
        {
            HeldCount = ctx.Held.List().Count;
        }
        catch (Exception)
        {
            // Keep the last count; the badge is only a hint.
        }
    }

    private CartLine? Find(Guid id) => Cart.Lines.FirstOrDefault(l => l.Id == id);

    private void Info(string text) => Show(text, isError: false);

    private void Error(string text) => Show(text, isError: true);

    /// <summary>The same text again (e.g. a second reprint) still notifies, so the message line visibly refreshes.</summary>
    private void Show(string text, bool isError)
    {
        if (text == Message) OnPropertyChanged(nameof(Message));
        Message = text;
        MessageIsError = isError;
    }
}
