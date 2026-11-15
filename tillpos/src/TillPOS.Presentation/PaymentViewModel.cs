using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TillPOS.Core.Payments;
using TillPOS.Core.Sales;
using TillPOS.Core.Security;
using TillPOS.Core.Shifts;

namespace TillPOS.Presentation;

/// <summary>Payment screen: cash (rounded to the currency fraction), card (exact) or split. Completing saves the bill first,
/// then prints; the drawer opens only when cash was taken. A printer failure never loses the bill. In Card mode there is
/// nothing to type: the screen shows the exact amount to charge (<see cref="CardAmountText"/>), and the keypad and quick-cash
/// buttons do nothing. Credit (only with a customer on the bill): nothing is taken; the customer's credit limit is checked in
/// ERPNext (refused over the limit or offline), a supervisor approves, and the bill goes on the customer's account.</summary>
public sealed class PaymentViewModel : ObservableObject
{
    private readonly TillContext ctx;
    private readonly SessionState session;
    private readonly IPaymentHost host;
    private readonly PaymentCalculator calculator;
    private readonly decimal grandTotal;
    private TenderKind kind;
    private bool editCard;
    private bool completed;
    private bool busy;
    private PaymentPlan? plan;
    private string message = "";

    public PaymentViewModel(TillContext ctx, SessionState session, IPaymentHost host, TenderKind initialKind)
    {
        this.ctx = ctx;
        this.session = session;
        this.host = host;
        calculator = new PaymentCalculator(host.Money);
        grandTotal = host.Cart.Totals().GrandTotal;
        // The bill as it is paid (a copy: the sale's list empties when the bill is completed).
        Lines = host.Lines.ToList();
        LineCount = host.ItemCount;
        Subtotal = Format.Money(host.Cart.SubtotalBeforeOffers());
        Discount = host.Discount;
        CustomerName = host.Cart.Customer?.Name ?? "";
        Vat = host.Vat;
        Cash.Changed += Recalculate;
        Card.Changed += Recalculate;

        SetKindCommand = new RelayCommand<string>(k =>
        {
            if (busy || !Enum.TryParse<TenderKind>(k, out var parsed)) return;
            if (parsed == TenderKind.Credit && !CanCredit) return;
            Kind = parsed;
        });
        QuickCashCommand = new RelayCommand<decimal>(amount => { if (ShowsCashEntry) Cash.Set(amount); });
        KeyCommand = new RelayCommand<string>(Key);
        CompleteCommand = new RelayCommand(Complete, () => !completed && !busy);
        BackCommand = new RelayCommand(host.BackFromPayment);

        kind = initialKind == TenderKind.Credit && !CanCredit ? TenderKind.Cash : initialKind;
        Recalculate();
        PrefillCash();
    }

    /// <summary>Deliveries: the cash box gets the exact amount due when Cash is chosen and nothing was typed yet.</summary>
    private void PrefillCash()
    {
        if (!host.PrefillExactCash || kind != TenderKind.Cash || Cash.Value is not null) return;
        Cash.Prefill(calculator.Plan(grandTotal, Tender.Cash(0m)).AmountDue);
    }

    /// <summary>The bill's lines (read-only on this screen), its line count, offers and VAT, as the sale screen showed them.</summary>
    public IReadOnlyList<SaleLine> Lines { get; }
    public string LineCount { get; }
    /// <summary>The bill at normal prices, before offers (shown above the offers when there are any).</summary>
    public string Subtotal { get; }
    public string Discount { get; }
    /// <summary>The bill's customer; empty for the counter's default customer.</summary>
    public string CustomerName { get; }
    public bool HasCustomer => CustomerName.Length > 0;

    /// <summary>Credit is offered only with a customer on the bill (never the counter's walk-in customer).</summary>
    public bool CanCredit => host.Cart.Customer is not null;
    public string Vat { get; }
    public bool HasOffers => Lines.Any(l => !string.IsNullOrEmpty(l.Offer));

    public NumericEntry Cash { get; } = new();
    public NumericEntry Card { get; } = new();
    public IReadOnlyList<decimal> QuickCash { get; } = [10m, 20m, 50m, 100m, 200m, 500m];
    public string GrandTotal => Format.Money(grandTotal);

    public TenderKind Kind
    {
        get => kind;
        set
        {
            if (!SetProperty(ref kind, value)) return;
            OnPropertyChanged(nameof(IsSplit));
            OnPropertyChanged(nameof(IsCard));
            OnPropertyChanged(nameof(IsCredit));
            OnPropertyChanged(nameof(ShowsCashEntry));
            OnPropertyChanged(nameof(CardAmountText));
            Recalculate();
            PrefillCash();
        }
    }

    public bool IsSplit => kind == TenderKind.Split;

    /// <summary>Card only: the whole bill goes on the card machine.</summary>
    public bool IsCard => kind == TenderKind.Card;

    /// <summary>Credit: the whole bill on the customer's account; nothing is taken now.</summary>
    public bool IsCredit => kind == TenderKind.Credit;

    /// <summary>The "Cash received" box, quick-cash buttons and Change band show (Cash and Split; not Card or Credit).</summary>
    public bool ShowsCashEntry => kind is TenderKind.Cash or TenderKind.Split;

    /// <summary>A credit sale is being checked or approved: the screen waits.</summary>
    public bool Busy
    {
        get => busy;
        private set
        {
            if (!SetProperty(ref busy, value)) return;
            CompleteCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>The credit sale being completed (credit check, supervisor PIN, save, print); null otherwise.</summary>
    public Task? CreditCompletion { get; private set; }

    /// <summary>Card mode: the exact bill total to charge on the card machine (never rounded); "" otherwise.</summary>
    public string CardAmountText => IsCard && Plan is { } p ? Format.Money(p.CardAmount) : "";
    public bool EditCard { get => editCard; set => SetProperty(ref editCard, value); }
    public PaymentPlan? Plan { get => plan; private set => SetProperty(ref plan, value); }
    public string AmountDue => Plan is null ? "" : Format.Money(Plan.AmountDue);
    public string Change => Plan is null ? "" : Format.Money(Plan.Change);
    public string Shortfall => Plan is null ? "" : Format.Money(Plan.Shortfall);
    public string Message { get => message; private set => SetProperty(ref message, value); }

    public RelayCommand<string> SetKindCommand { get; }
    public RelayCommand<decimal> QuickCashCommand { get; }
    public RelayCommand<string> KeyCommand { get; }
    public RelayCommand CompleteCommand { get; }
    public RelayCommand BackCommand { get; }

    public void Complete()
    {
        if (completed || busy || Plan is not { } p) return;
        if (p.Kind == TenderKind.Credit)
        {
            CreditCompletion = CompleteOnCreditAsync(p);
            return;
        }
        if (!p.IsComplete)
        {
            Message = $"Still to pay {Format.Money(p.Shortfall)}";
            return;
        }

        if (session.Cashier is not { } cashier || session.Shift is not { } shift)
        {
            Message = "No open shift — log in again.";
            return;
        }
        Finish(p, cashier, shift);
    }

    /// <summary>Credit: the customer's limit is checked in ERPNext (this till's credit bills not uploaded yet count too), then a
    /// supervisor approves; refused over the limit, when ERPNext cannot be reached, or without the PIN.</summary>
    private async Task CompleteOnCreditAsync(PaymentPlan p)
    {
        if (host.Cart.Customer is not { } customer)
        {
            Message = "Choose the customer first (F1): a credit sale goes on their account.";
            return;
        }
        if (session.Cashier is not { } cashier || session.Shift is not { } shift)
        {
            Message = "No open shift — log in again.";
            return;
        }

        Busy = true;
        try
        {
            Message = "Checking the customer's credit limit in ERPNext…";
            TillPOS.Sync.Customers.CreditDecision decision;
            try
            {
                if (ctx.CreditCheck is null) throw new InvalidOperationException("No ERPNext on this till.");
                using var timeout = new CancellationTokenSource(ctx.CreditCheckTimeout);
                decision = await ctx.CreditCheck(customer.Id, grandTotal, timeout.Token);
            }
            catch (Exception)
            {
                Message = "Cannot reach ERPNext to check the credit limit. Take cash or card, or try again when the till is online.";
                return;
            }
            if (!decision.Allowed)
            {
                Message = $"Credit refused. {decision.Message}";
                ctx.Dialogs.Info($"Credit refused for {customer.Name}.\n\n{decision.Message}\n\nTake cash or card instead.");
                return;
            }

            Message = "";
            var supervisor = await new SupervisorGate(ctx, session).ApproveAsync(ApprovalAction.CreditSale,
                $"Credit sale {Format.Money(grandTotal)} to {customer.Name}. {decision.Message}", amount: grandTotal);
            if (supervisor is null)
            {
                Message = "The credit sale was not approved.";
                return;
            }
            Finish(p, cashier, shift);
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Saves the bill, then prints it (the drawer opens only when cash was taken) and leaves the screen.</summary>
    private void Finish(PaymentPlan p, Cashier cashier, ShiftOpening shift)
    {
        Receipt receipt;
        try
        {
            receipt = host.Record(p, cashier, shift);
        }
        catch (Exception ex)
        {
            Message = $"Could not save the bill: {ex.Message}";
            return;
        }
        completed = true;
        CompleteCommand.NotifyCanExecuteChanged();
        string? printError = null;
        try
        {
            ctx.Output.Print(receipt, openDrawer: p.CashTendered > 0m);
        }
        catch (Exception ex)
        {
            printError = ex.Message;
        }
        host.Completed(receipt, printError);
    }

    private void Key(string? key)
    {
        if (!ShowsCashEntry) return;              // Card and Credit: nothing to type, the amount is the exact total
        var entry = IsSplit && EditCard ? Card : Cash;
        if (key == ".") entry.Dot();
        else if (key == "⌫") entry.Backspace();
        else if (key == "C") entry.Clear();
        else if (key is { Length: 1 }) entry.Digit(key[0]);
    }

    private void Recalculate()
    {
        try
        {
            Plan = kind switch
            {
                TenderKind.Card => calculator.Plan(grandTotal, Tender.Card()),
                TenderKind.Credit => calculator.Plan(grandTotal, Tender.Credit()),
                TenderKind.Split => calculator.Plan(grandTotal, Tender.Split(Card.Value ?? 0m, Cash.Value ?? 0m)),
                _ => calculator.Plan(grandTotal, Tender.Cash(Cash.Value ?? 0m)),
            };
            Message = "";
        }
        catch (ArgumentOutOfRangeException ex)
        {
            Plan = null;
            Message = ex.Message.Split(" (Parameter", StringSplitOptions.None)[0];
        }
        OnPropertyChanged(nameof(AmountDue));
        OnPropertyChanged(nameof(CardAmountText));
        OnPropertyChanged(nameof(Change));
        OnPropertyChanged(nameof(Shortfall));
    }
}
