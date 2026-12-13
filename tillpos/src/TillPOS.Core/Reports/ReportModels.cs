namespace TillPOS.Core.Reports;

/// <summary>Which bills the payment filter keeps: those that include that payment type (so "Cash" includes split bills).</summary>
public enum PaymentFilter { All, Cash, Card, Split, Credit }

/// <summary>How the period tabs group the bills. Weeks run Monday to Sunday.</summary>
public enum ReportGrouping { Day, Week, Month }

/// <summary>The filters of the Reports window. Days are shop-time calendar dates; <see cref="To"/> is inclusive. Cashier and
/// Counter null = all.</summary>
public sealed record ReportFilter(DateOnly From, DateOnly To, string? Cashier, string? Counter, PaymentFilter Payment, ReportGrouping Grouping);

/// <summary>The money of some bills by payment type. CashKept is the cash that stayed in the drawer (tendered less change);
/// SplitCash and SplitCard are the parts of split bills, already included in CashKept and Card; Credit is on account.</summary>
public sealed record PaymentSplit(decimal CashKept, decimal Card, decimal SplitCash, decimal SplitCard, decimal Credit)
{
    public static readonly PaymentSplit Zero = new(0m, 0m, 0m, 0m, 0m);
}

/// <summary>The totals of some bills, with the shift (Z) report's arithmetic. Amounts include VAT. Gross − Offers = Sales;
/// Sales + ReturnsAmount + Rounding = NetSales.</summary>
public sealed record ReportSummary(int Bills, int Returns, decimal Gross, decimal Offers, decimal Sales, decimal ReturnsAmount,
    decimal Rounding, decimal NetSales, decimal Vat, decimal NetExclVat, PaymentSplit Money);

/// <summary>One day, week or month of the summary.</summary>
public sealed record PeriodRow(string Period, DateOnly Start, ReportSummary Summary);

/// <summary>One day, week or month of sales by type. Counter, delivery-paid, credit (with its returns) and other returns add
/// up to the period's sales and returns; deliveries made, unpaid at the period's end and cancelled are worth their bill.</summary>
public sealed record TypeRow(string Period, DateOnly Start, int CounterCount, decimal CounterAmount, int DeliveryMadeCount,
    decimal DeliveryMadeWorth, int DeliveryPaidCount, decimal DeliveryPaidAmount, int DeliveryUnpaidCount, decimal DeliveryUnpaidWorth,
    int DeliveryCancelledCount, decimal DeliveryCancelledWorth, int CreditCount, decimal CreditAmount, decimal CreditReturns,
    int ReturnsCount, decimal ReturnsAmount, PaymentSplit Money);

/// <summary>One cashier's bills (sales and returns) and what they took, after change.</summary>
public sealed record CashierRow(string Cashier, int Bills, decimal Net, PaymentSplit Money);

/// <summary>An item's movement in the period (items sold, not shelf stock), in the UOM it was sold in.</summary>
public sealed record ItemRow(string ItemCode, string ItemName, string Department, string Uom, decimal Sold, decimal Returned, decimal Net, decimal Amount);

/// <summary>A name with a count of bills and an amount: a department, a credit customer.</summary>
public sealed record NamedTotal(string Name, int Count, decimal Amount);

/// <summary>A shift with its cash and card figures exactly as closed; an open shift has zeros and no ClosedAt.</summary>
public sealed record ShiftRow(string Shift, string Counter, string OpenedBy, DateTimeOffset OpenedAt, DateTimeOffset? ClosedAt,
    decimal CashExpected, decimal CashCounted, decimal CashDifference, decimal CardExpected, decimal CardCounted, decimal CardDifference);

/// <summary>Something done at the till: a supervisor approval (by its action name), a hold, recall or reprint, or a return.</summary>
public sealed record ActivityRow(DateTimeOffset At, string What, string Cashier, string? ApprovedBy, string? Bill, string? Item, decimal Amount, string? Reason);
