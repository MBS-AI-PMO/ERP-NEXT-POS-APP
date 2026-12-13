# TillPOS Reports — design

Date: 13 Dec 2026. Status: written up from the owner's answers; waiting for the owner's approval.

## Why

ERPNext has turned out to be wrong in places: tens of thousands of POS Invoices were never consolidated, and the change on
557 split bills was dropped. The owner wants **a second source of truth on the till itself**, which the accountant can open
and hold up against ERPNext.

Each till already keeps every bill it ever made, for good, in its own SQLite database (`receipt`, `shift`, `day_end`,
`approval_log`, `delivery`, `shift_event`). Nothing in a till's own sales history is ever deleted. So the data exists; what
is missing is a way to read it.

## Who uses it

- **The accountant, or a manager, at the till.** They open the reports with a **supervisor PIN**. Cashiers cannot open them.
- Reading reports never changes a bill, a shift, or anything in ERPNext.

## Goals

A **Reports** screen on each till, showing **that till's own records** (per-till; approach A below). It has:

**Filters**, applied to every report:
- **Period:** from date to date, with presets: Today, Yesterday, This week, Last week, This month, Last month, Since the
  start.
- **Group by:** day, week or month, for the tabs that list periods.
- **Cashier:** all, or one.
- **Counter:** all, or one. A till can serve more than one counter.
- **Payment:** all, cash, card, split, or credit (on account).

**Reports**, as tabs on one screen:
1. **Summary** for the period:
   - bills, returns, gross at normal price, offers/discounts, net sales, VAT, net excl. VAT, rounding;
   - money: **cash kept in the drawer (after change)**, card, credit (on account), and deliveries made but still unpaid.
2. **Sales by type** (segregated; the owner asked for it explicitly). One row per period, grouped **daily, weekly or
   monthly**, with the type of sale kept apart:
   - **Counter sales:** count and amount.
   - **Delivery orders:**
     - made in the period: count and worth;
     - paid in the period: count and amount;
     - still unpaid at the end of the period: count and worth.
   - **Credit sales (on account):** count and amount, and credit returns.
   - **Payments:** cash kept (after change), card, the card part and cash part of split bills, and the credit total.
   - **Returns:** count and amount.

   Each column has a total for the whole range, so the owner can read figures such as "this month: N delivery orders worth
   AED X, credit AED Y, cash AED Z" in one place. Weeks run Monday to Sunday; this is the builder's call, stated on screen.
3. **By day / week / month:** the summary columns, one row per day, week or month, chosen with the same grouping switch.
   "By month" is "monthly total sales".
4. **By cashier:** bills, sales, and each payment type per cashier.
5. **Shifts:** for each shift: opened and closed by, times, counter, and cash and card expected / counted / difference.
6. **Item movement:** for each item, quantity sold, quantity returned, net quantity, and amount, for the period (or since
   the start). It can be filtered by department and searched by name or code. This is **not** shelf stock; the owner
   confirmed it means items sold in a period.
7. **Departments:** sales per item group.
8. **Credit customers:** credit sales and credit returns per customer.
9. **Activity:** returns, line and bill voids, held bills deleted, no-sale drawer opens, reprints, and every supervisor
   approval with who approved it.
10. **ERPNext match:** one row per day showing the till's totals beside ERPNext's totals for **this till's** bills:
    - bill count and grand total;
    - bills not yet in ERPNext, or failed;
    - bills in ERPNext that were never consolidated (status "Paid");
    - split bills whose change ERPNext did not record.

    Differences are highlighted. It uses **read-only** ERPNext calls, which the till user can already make, and only works
    while online. When offline it says so; the other tabs still work.

**Output:**
- **Export to Excel** (.xlsx) of the tab on screen, or of all tabs, with the filters written at the top.
- **Print** the Summary on the receipt printer, like the Z report.

## Non-goals

- **Whole-shop (combined) reports.** Each till reports its own counter only. A shared-folder combination (approach B) may
  come later; nothing here should block it.
- Shelf stock or stock counts.
- Writing anything to ERPNext.
- Deleting or moving old bills off the till.
- A separate "manager" or "accountant" role. The supervisor PIN is used (see "Calls made").

## Anti-goals

- **Billing must never slow down.** Opening or filtering a report must not block the sale screen, the scanner, or uploads.
  A report over a full year on a busy till (about 250,000 bills) must not freeze the till.
- **The till's figures must be the till's own.** No report may quietly take numbers from ERPNext, except the ERPNext column
  of the match tab. Otherwise it stops being a second source of truth.
- **Cash must be what really stayed in the drawer.** Change given is deducted (on split bills too), the same rule as the
  shift report.

## Constraints

- **Stack and storage:** .NET 10 WPF, the existing SQLite database, and xUnit tests, following the screens that already
  exist (`DayEnd`, `TodaysBills`). Bills are stored as JSON in `receipt.json`.
- **Same arithmetic as the shift and Day End reports.** Figures must agree with `ShiftReport` and `DayEndReport` for the
  same bills: rounding, VAT, credit, and returns. Reuse that code where possible, so the Z report and the Reports screen
  can never disagree.
- **Must fit the screen at any window size.** The till already scales screens to fit, and tables may scroll inside their
  own area.
- **Opening the reports (the owner's answer: "option 2"):**
  - Reports opens in a **separate window**, so the cashier keeps selling while the accountant reads.
  - It opens from a "Reports" button on the login screen (next to Day End) and on the sale screen. Each time a supervisor
    PIN is needed, whoever is logged in, and each opening is logged as a new approval action `ReportsOpened`.
  - Queries run in the background, and the sale screen never waits for them.
  - Closing the till's shift or logging out does not need the Reports window closed.
  - Only one Reports window is open at a time.
  - My call: a barcode scanned while the Reports window has focus is passed on to the main window's current screen (sale,
    returns or deliveries), as if that screen had focus, so a scan is never lost or typed into a report filter.
- **Excel export (the owner's answer: "save to a fixed folder"):**
  - Files go to `C:\TillPOS Reports\` on the till, one file per export.
  - The file name holds the till, the report and the period, e.g. `TILL1 Sales by type 2026-11-01 to 2026-11-30.xlsx`.
  - After saving, the window shows the full path and an "Open folder" button.
  - My call: the folder is created when needed and is not configurable in this version.
- **The ERPNext match must use filters the API supports**, and must be fast enough over a month.

## Approaches considered

- **A. Per-till reports from each till's own database** (**chosen** by the owner, "for now go with A"). Simplest, works
  offline, nothing shared. The accountant looks at each till, or adds the two Excel exports together.
- **B. Both tills copy their bills to a shared network folder,** and reports read all of them. This gives one shop-wide
  report and a backup copy off the till. It needs the tills to be on the same network as the folder. Deferred.
- **C. Combined figures taken from ERPNext.** Rejected: that is the system being checked.

## Calls made (the owner can change them)

- Access uses the existing **supervisor PIN**, not a new role.
- Excel export uses a library such as ClosedXML, chosen by the builder. CSV is not enough for the accountant.
- Item movement counts a scale-label line's weight as its quantity, in the item's selling UOM.
- Cash, card and credit follow the payment type. A split bill's card part counts as card and its cash kept as cash.
- Deliveries: a delivery counts as a sale on the day it is **paid**, as in the shift report. Unpaid deliveries are shown
  separately on the Summary.

## Decisions from the builder check (my calls; the owner can change them)

- **A "day" is the shop-time calendar date of each bill's `CreatedAt`**, the same as ERPNext's `posting_date` and the 9 Nov
  day report. Weeks and months follow from that.
  - Consequence: a day's figures do not equal a Z report for a shift that ran past midnight, and the screen says so.
  - The **Shifts** tab lists every shift that has any bill in the period, with its figures exactly as closed (from the stored
    closing). That is where the Z-report figures are found.
  - Period totals are always computed from the bills, so the open shift's bills count in "Today".
  - Reusing `ShiftReport`/`DayEndReport` means reusing their per-bill arithmetic (rounding, credit, returns, VAT of credit
    bills), not their reliance on the stored closing.
- **ERPNext match:**
  - "This till's bills" are those whose `posa_client_request_id` starts with this till's `TILLn-`. This covers POS
    Invoices (sales and returns) and credit Sales Invoices.
  - Cancelled documents (docstatus 2) are not counted, but a till bill whose only ERPNext copy is cancelled is flagged.
  - Totals compare the till's `GrandTotal` with ERPNext's `grand_total` (before 0.25 cash rounding), so normal rounding is
    never a difference. Cash rounding is shown as its own column.
  - ERPNext bills with this till's prefix that the till has no record of are flagged.
- **Payment filter:**
  - It selects bills that **include** that payment type, so "Cash" includes split bills.
  - The money columns always show only that type's own amount, so the cash total still equals the cash kept in the drawer.
  - It does not apply to the Shifts and Activity tabs, where it is shown greyed out.
  - On Item movement it selects the lines of the bills it selects.
- **Delivery orders in a period** are counted from the `delivery` table:
  - made: `created_at` in the period;
  - paid: the paid bill's date in the period;
  - still unpaid at the end of the period: made on or before the end, and not paid or cancelled by then;
  - cancelled: cancelled in the period, shown separately.

  Each shows a count and a value. The Summary's "unpaid" figure is the one at the end of the period.

## Left to the builder

- How queries are made fast. Options include indexes or summary columns added through a migration, or a background
  thread. The anti-goals above must hold.
- Screen layout details, within the existing look.
- How each tab is laid out in Excel.
