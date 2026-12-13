# TillPOS Reports Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Give each till a supervisor-only Reports window built from its own bills (summary, sales by type, by
day/week/month, cashiers, shifts, item movement, departments, credit customers, activity, ERPNext match), with Excel export
and a printed summary. Nothing in billing, the Z report, Day End or syncing may change.

**Architecture:** Read-only. Pure calculators go in `TillPOS.Core/Reports`; they take bills and return rows, using the same
per-bill arithmetic as `ShiftReport`. New read-only queries (plus two new indexes) go in the existing stores. A read-only
ERPNext reader goes in `TillPOS.Sync/Reports`. `ReportsViewModel` lives in Presentation; a non-modal `ReportsWindow` and the
Excel writer go in App and Printing. No existing method changes its behaviour. The one refactor, extracting
`MainWindow.RouteScan`, keeps the existing routing exactly.

**Tech Stack:** .NET 10 WPF, SQLite (Microsoft.Data.Sqlite), CommunityToolkit.Mvvm, xUnit, ClosedXML (new, in
TillPOS.Printing).

**Spec:** `docs/superpowers/specs/2026-12-13-tillpos-reports-design.md`

## Global Constraints

- **Owner's hard rule:** "make sure currently z report or day end report or syncing or any other functionality never hurt".
  - No existing public method changes signature or behaviour.
  - The existing tests all stay green, untouched (1,212 today).
- **Read-only:**
  - no `UPDATE`/`DELETE`/`INSERT` on existing tables;
  - the only schema change is two `CREATE INDEX IF NOT EXISTS`;
  - the only write is the `ReportsOpened` approval record.
- **A day** is the shop-time (UTC+4, `ErpFormat.ErpOffset`) calendar date of `Receipt.CreatedAt`. Weeks run Monday to Sunday.
  Months are calendar months.
- **Cash is what stayed in the drawer:** cash rows minus `Change`. Split bills count their card part as card and their cash
  kept as cash. Credit bills count `GrandTotal` as credit.
- **Arithmetic is the same as `ShiftReport.Build`:**
  - Sales = Σ sale `GrandTotal`;
  - Returns = Σ return `GrandTotal`;
  - Offers = Σ max(0, R(PriceListRate×Qty) − Amount) over sale lines;
  - Gross = Sales + Offers;
  - Rounding = Σ `RoundingDifference`;
  - Net = Sales + Returns + Rounding;
  - VAT = Σ `TotalTaxes`, NetExcl = Σ `NetTotal`;
  - R = `Rounder.Round(v, money)`.
- **Excel folder:** `C:\TillPOS Reports\`. The file name is `{TILLn} {Report} {from:yyyy-MM-dd} to {to:yyyy-MM-dd}.xlsx`.
- **Access:** a supervisor PIN every time, logged as `ApprovalAction.ReportsOpened`. The new action is appended to the end of
  the enum.
- **The Reports window** is non-modal and single-instance. The sale screen never waits on a report query.
- **ERPNext** is read only (`GetListAsync`). Bills are matched by `posa_client_request_id` starting `{TILLn}-`, on POS Invoice
  and Sales Invoice.
- **Version** `1.7.0`.

## Review Focus

1. **A shift that runs past midnight:** "Today" counts only bills dated today; the Shifts tab still shows the whole shift as
   closed. Tested in Task 1 (date bucketing) and Task 2 (`ShiftsOverlapping`).
2. **A split bill with change** (card 10 + cash 90 on 27.99): cash kept is 18.00, card is 10.00, and the "Cash" filter
   includes it. Tested in Task 1.
3. **A year of bills on a busy till:** loading never blocks the UI thread, and a new filter cancels the previous load.
   Tested in Task 4.
4. **The ERPNext match while offline,** or with ERPNext erroring: the tab says "Cannot reach ERPNext" and the other tabs keep
   their data. Tested in Task 4.
5. **A scan while the Reports window has focus** reaches the sale screen and never types into a filter box. Covered by Task 6's
   dev-till check: the routing is the extracted `RouteScan`, which existing scan tests already cover.

---

### Task 1: Report calculators (Core)

**Files:**
- Create: `tillpos/src/TillPOS.Core/Reports/ReportModels.cs`, `tillpos/src/TillPOS.Core/Reports/SalesReports.cs`
- Test: `tillpos/tests/TillPOS.Tests/Core/SalesReportsTests.cs`

**Interfaces:**
- Produces:
  - `enum PaymentFilter { All, Cash, Card, Split, Credit }`
  - `enum ReportGrouping { Day, Week, Month }`
  - `record ReportFilter(DateOnly From, DateOnly To, string? Cashier, string? Counter, PaymentFilter Payment, ReportGrouping Grouping)`.
    `To` is inclusive.
  - `record PaymentSplit(decimal CashKept, decimal Card, decimal SplitCash, decimal SplitCard, decimal Credit)`
  - `record ReportSummary(int Bills, int Returns, decimal Gross, decimal Offers, decimal Sales, decimal ReturnsAmount, decimal Rounding, decimal NetSales, decimal Vat, decimal NetExclVat, PaymentSplit Money)`
  - `record PeriodRow(string Period, DateOnly Start, ReportSummary Summary)`
  - `record TypeRow(string Period, DateOnly Start, int CounterCount, decimal CounterAmount, int DeliveryMadeCount, decimal DeliveryMadeWorth, int DeliveryPaidCount, decimal DeliveryPaidAmount, int DeliveryUnpaidCount, decimal DeliveryUnpaidWorth, int DeliveryCancelledCount, decimal DeliveryCancelledWorth, int CreditCount, decimal CreditAmount, decimal CreditReturns, int ReturnsCount, decimal ReturnsAmount, PaymentSplit Money)`
  - `record CashierRow(string Cashier, int Bills, decimal Net, PaymentSplit Money)`
  - `record ItemRow(string ItemCode, string ItemName, string Department, string Uom, decimal Sold, decimal Returned, decimal Net, decimal Amount)`
  - `record NamedTotal(string Name, int Count, decimal Amount)`
  - `record ShiftRow(string Shift, string Counter, string OpenedBy, DateTimeOffset OpenedAt, DateTimeOffset? ClosedAt, decimal CashExpected, decimal CashCounted, decimal CashDifference, decimal CardExpected, decimal CardCounted, decimal CardDifference)`
    - built by `SalesReports.Shifts(IReadOnlyList<(ShiftOpening, ShiftClosing?)> shifts, Func<string,bool> isCash)`;
    - the figures come from the stored closing, exactly as closed;
    - an open shift has zeros and a null `ClosedAt`.
  - `record ActivityRow(DateTimeOffset At, string What, string Cashier, string? ApprovedBy, string? Bill, string? Item, decimal Amount, string? Reason)`
    - built by `SalesReports.Activity(IReadOnlyList<ApprovalRecord> approvals, IReadOnlyList<ShiftEvent> events, IReadOnlyList<Receipt> returns)`;
    - holds approvals by action name, holds, recalls and reprints, and returns with their reason;
    - newest first.
  - `static class SalesReports` in `SalesReports.cs`:
    - `DateOnly DayOf(DateTimeOffset at)`: shop day, UTC+4.
    - `DateOnly PeriodStart(DateOnly day, ReportGrouping g)`: Monday of the week, or the 1st of the month.
    - `string PeriodLabel(DateOnly start, ReportGrouping g)`: `"2026-11-09"`, `"Week of 2026-11-09"`, `"2026-11"`.
    - `PaymentSplit Money(Receipt r, Func<string,bool> isCash, Func<string,bool> isCard)`
    - `IReadOnlyList<Receipt> Apply(IEnumerable<Receipt> bills, ReportFilter f, Func<string,bool> isCash, Func<string,bool> isCard)`.
      Applies the date range (by `DayOf`), the cashier (`CashierName ?? Cashier`), the counter (`CounterName`) and the payment
      filter. A bill matches "Cash" when it has any cash row and is not credit, "Split" when it has both cash and card, and
      "Credit" when `IsCredit`.
    - `ReportSummary Summarize(IReadOnlyList<Receipt> bills, MoneySettings money, Func<string,bool> isCash, Func<string,bool> isCard)`
    - `IReadOnlyList<PeriodRow> ByPeriod(...)` with the same parameters plus a `ReportGrouping`.
    - `IReadOnlyList<TypeRow> ByType(IReadOnlyList<Receipt> bills, IReadOnlyList<Delivery> deliveries, ReportFilter f, MoneySettings money, Func<string,bool> isCash, Func<string,bool> isCard)`
    - `IReadOnlyList<CashierRow> ByCashier(...)`
    - `IReadOnlyList<ItemRow> ItemMovement(IReadOnlyList<Receipt> bills, Func<string,string> departmentOf, MoneySettings money)`
    - `IReadOnlyList<NamedTotal> Departments(...)`
    - `IReadOnlyList<NamedTotal> CreditCustomers(...)`

- [ ] **Step 1: Write the failing tests** in `SalesReportsTests.cs`. Build bills with a helper like `CreditSaleTests.Bill`.
  - `Day_is_the_shop_date`: a bill at 2026-11-09 21:30Z gives `DayOf` = 2026-11-10.
  - `Weeks_start_on_monday_and_months_on_the_first`: `PeriodStart(2026-11-12, Week)` = 2026-11-09; Month gives 2026-11-01.
  - `Split_bill_cash_kept_excludes_change`: card 10 + cash 90, change 72.00, grand 27.99 gives `Money` = (CashKept 18.00,
    Card 10, SplitCash 18.00, SplitCard 10, Credit 0).
  - `Cash_filter_includes_split_and_excludes_card_only_and_credit`.
  - `Summary_equals_the_shift_report_for_the_same_bills`:
    - bills: one cash, one card, one split, one credit, one return and one offer line;
    - build `ShiftReport.Build` on them;
    - assert `Sales`, `ReturnsAmount`, `Offers` (= details discount), `Rounding` and `NetSales` are equal;
    - assert the summary's CashKept + Card + Credit equals the details' payments total.
  - `By_type_separates_counter_delivery_and_credit`:
    - one counter sale, one delivery-paid sale (`IsDelivery`), one credit sale;
    - deliveries: one made and still open, one cancelled in range, one made before the range and paid in it;
    - assert every count and amount in the single Month row.
  - `Unpaid_at_period_end_counts_deliveries_paid_after_it`: made on 28 Nov, paid on 2 Dec. The November row has unpaid 1; the
    December row has paid 1.
  - `Item_movement_sums_sold_and_returned`: 3 sold, 1 returned gives Net 2 and Amount = sale − return.
- [ ] **Step 2: Run them to make sure they fail.**
  Run: `dotnet test TillPOS.slnx --filter FullyQualifiedName~SalesReportsTests`. Expected: build errors (types missing).
- [ ] **Step 3: Implement the models and `SalesReports`.**
  - Reuse `Rounder.Round`.
  - Use `ErpOffset = +4h` as a private const `ShopOffset = TimeSpan.FromHours(4)` in Core. Core must not reference Sync.
  - For `ByType` deliveries:
    - made: `CreatedAt` day in the period;
    - cancelled: `Status == Cancelled` and `ClosedAt` in the period;
    - unpaid at period end: `CreatedAt` ≤ the end of the period and (`Status == Open`, or `ClosedAt` > the end of the period).
      The end of the period is the last day 23:59:59.9999 shop time.
    - Worth is `Bill.GrandTotal`.
- [ ] **Step 4: Run the tests and make sure they pass.**
  Same command. Expected: PASS. Then run the full suite: `dotnet test TillPOS.slnx`. Expected: all pass.
- [ ] **Step 5: Commit** with the message `feat(tillpos): report calculators (read-only, same arithmetic as the Z report)`.

### Task 2: Read-only queries and indexes (Data)

**Files:**
- Modify: `tillpos/src/TillPOS.Data/Migrations.cs` (append one entry), `ReceiptStore.cs`, `DeliveryStore.cs`, `ShiftStore.cs`,
  `SecurityStores.cs` (add methods only)
- Test: `tillpos/tests/TillPOS.Tests/Data/ReportQueriesTests.cs`; update `TillDbTests` only if it asserts the schema version
  number.

**Interfaces:**
- Produces:
  - `ReceiptStore.Between(DateTimeOffset from, DateTimeOffset toExclusive) -> IReadOnlyList<Receipt>`, oldest first.
  - `DeliveryStore.CreatedBefore(DateTimeOffset toExclusive) -> IReadOnlyList<Delivery>`, any status.
  - `ShiftStore.ShiftsOverlapping(DateTimeOffset from, DateTimeOffset toExclusive) -> IReadOnlyList<(ShiftOpening Opening, ShiftClosing? Closing)>`
  - `ShiftStore.EventsBetween(DateTimeOffset from, DateTimeOffset toExclusive) -> IReadOnlyList<ShiftEvent>`
  - `ApprovalStore.Between(DateTimeOffset from, DateTimeOffset toExclusive) -> IReadOnlyList<ApprovalRecord>`
  - New migration: `CREATE INDEX IF NOT EXISTS ix_receipt_created ON receipt(created_at); CREATE INDEX IF NOT EXISTS ix_approval_at ON approval_log(at);`

- [ ] **Step 1: Write the failing tests.**
  - `Between_returns_bills_in_range_oldest_first_and_excludes_the_end`.
  - `ShiftsOverlapping_includes_a_shift_open_across_midnight_and_the_open_shift`.
  - `CreatedBefore_returns_open_paid_and_cancelled`.
  - `Approvals_and_events_between`.
  (Task 1 also gets tests `Shifts_show_the_closing_as_stored` and `Activity_lists_approvals_events_and_returns_newest_first`.)
  - `Migration_adds_the_indexes_and_keeps_all_data`: fill one row in each table, run `TillDb` from `SchemaVersion − 1`, assert
    the rows are unchanged and the indexes exist (via `sqlite_master`).
- [ ] **Step 2: Run them to make sure they fail.**
  Run: `dotnet test TillPOS.slnx --filter FullyQualifiedName~ReportQueriesTests`. Expected: FAIL (methods missing).
- [ ] **Step 3: Implement the methods.**
  - Use `SELECT` only, with timestamps formatted like `ReceiptStore.Since`: UTC `"O"`.
  - `ShiftsOverlapping` must match the shift table's stored column formats. Read `ShiftStore.Open` and `Close` first.
- [ ] **Step 4: Run the tests and make sure they pass.** Then run the full suite. Expected: all pass, including every existing
  migration test.
- [ ] **Step 5: Commit** with the message `feat(tillpos): read-only report queries and date indexes`.

### Task 3: ERPNext match (Sync, read-only)

**Files:**
- Create: `tillpos/src/TillPOS.Sync/Reports/ErpMatchReader.cs`, `tillpos/src/TillPOS.Core/Reports/ErpMatch.cs`
- Test: `tillpos/tests/TillPOS.Tests/Sync/ErpMatchTests.cs`

**Interfaces:**
- Produces:
  - `record ErpBill(string ClientId, string Doctype, DateOnly PostingDate, int DocStatus, decimal GrandTotal, string Status, bool IsReturn, decimal ChangeAmount)`
  - `record MatchRow(DateOnly Day, int TillBills, decimal TillTotal, int ErpBills, decimal ErpTotal, int NotInErp, int NotConsolidated, int LostChange, int ErpOnly, int CancelledInErp, decimal Difference)`
  - `static class ErpMatch { IReadOnlyList<MatchRow> Compare(IReadOnlyList<Receipt> tillBills, IReadOnlyList<ErpBill> erpBills) }`
    in Core. "Lost change" means a till bill with `Change > 0` whose ERP copy has `ChangeAmount == 0`. "Not consolidated"
    means a POS Invoice with `Status == "Paid"`.
  - `sealed class ErpMatchReader(IErpClient erp) { Task<IReadOnlyList<ErpBill>> ReadAsync(string till, DateOnly from, DateOnly to, CancellationToken ct) }`.
    - It pages `ListQuery` 500 at a time, with `ORDER BY name asc`, on POS Invoice and Sales Invoice.
    - Filters: `posa_client_request_id like "{till}-%"`, `posting_date between`, `docstatus in [1,2]`.

- [ ] **Step 1: Write the failing tests.**
  - `Matching_bills_give_no_difference`.
  - `A_bill_not_in_ErpNext_is_counted_for_its_day`.
  - `A_paid_POS_invoice_is_not_consolidated_but_a_consolidated_one_is_fine`.
  - `Split_bill_with_change_zero_in_erp_is_lost_change`.
  - `Erp_bill_unknown_to_the_till_is_flagged`.
  - `Cancelled_only_copy_is_flagged_and_not_counted`.
  - `Reader_pages_and_reads_both_doctypes`: with `FakeErp` holding 600 POS rows and 2 Sales Invoice rows, assert 602 are
    returned and the filters were sent.
  - `Reader_never_writes`: `FakeErp.Inserted` and `FakeErp.Submitted` stay empty.
- [ ] **Step 2: Run them to make sure they fail.**
  Run: `dotnet test TillPOS.slnx --filter FullyQualifiedName~ErpMatchTests`. Expected: FAIL.
- [ ] **Step 3: Implement.**
  - If `FakeErp` cannot filter `like` or `in`, extend `FakeErp` for those operators only. That is test code; the product code
    is unchanged.
- [ ] **Step 4: Run the tests and make sure they pass,** then the full suite.
- [ ] **Step 5: Commit** with the message `feat(tillpos): read-only ERPNext match for the till's own bills`.

### Task 4: ReportsViewModel (Presentation)

**Files:**
- Create: `tillpos/src/TillPOS.Presentation/ReportsViewModel.cs`
- Modify:
  - `tillpos/src/TillPOS.Core/Security/Security.cs`: append `ReportsOpened` at the end of the enum.
  - `tillpos/src/TillPOS.Presentation/Abstractions.cs`: add an init-only `TillContext.ErpMatch` of type
    `Func<string, DateOnly, DateOnly, CancellationToken, Task<IReadOnlyList<ErpBill>>>?`, null when there is no ERPNext.
  - `IDialogs`: add `void ShowReports(ReportsViewModel vm)`.
  - `IReceiptOutput`: add `void PrintReportSummary(string title, ReportFilter filter, ReportSummary summary, string printedBy)`.
  - Update the fakes: `FakeDialogs.ShowReports` records the vm; `FakeOutput` records the calls.
  - `LoginViewModel` and `SaleViewModel`: add `ReportsCommand` only.
- Test: `tillpos/tests/TillPOS.Tests/Presentation/ReportsViewModelTests.cs`

**Interfaces:**
- Consumes: Tasks 1–3.
- Produces:
  - `static Task OpenAsync(TillContext ctx, SessionState session)`:
    - asks for a supervisor PIN through `SupervisorGate.ApproveBySupervisorAsync(ApprovalAction.ReportsOpened, "Open reports", ...)`;
    - on success calls `ctx.Dialogs.ShowReports(new ReportsViewModel(ctx, supervisor))`.
  - `ReportsViewModel` properties:
    - `Filter` fields: `From`, `To`, `Cashier`, `Counter`, `Payment`, `Grouping`;
    - `Presets` (Today, Yesterday, This week, Last week, This month, Last month, Since the start) and `ApplyPresetCommand`;
    - `Cashiers` and `Counters`, taken from the bills;
    - `Summary`, `TypeRows`, `PeriodRows`, `CashierRows`, `ShiftRows`, `ItemRows` (with `ItemSearch` and `Department` filter),
      `DepartmentRows`, `CreditRows`, `ActivityRows`, `MatchRows`;
    - `IsLoading`, `Message`, and `LoadTask` (exposed for tests).
  - `ReportsViewModel` commands: `RefreshCommand`, `LoadMatchCommand`, `ExportCommand` (current tab), `ExportAllCommand`,
    `PrintSummaryCommand`, `OpenFolderCommand`.
  - `ReportsViewModel` constructor arguments: `(TillContext ctx, Cashier supervisor, Func<DateTimeOffset> now, IReportExporter exporter)`.
  - `interface IReportExporter { string Save(ReportExport export, string folder); }` with
    `record ReportExport(string Till, string Report, ReportFilter Filter, IReadOnlyList<(string Sheet, IReadOnlyList<string> Header, IReadOnlyList<IReadOnlyList<object?>> Rows)> Sheets)`.

- [ ] **Step 1: Write the failing tests.**
  - `Opening_needs_a_supervisor_pin_and_is_logged`: a cashier PIN gives no window; the supervisor PIN gives one
    `ReportsOpened` approval.
  - `Loads_in_the_background_and_a_new_filter_cancels_the_old_load`.
  - `This_month_preset_sets_first_to_today`.
  - `Totals_come_from_this_tills_bills_only` (no ERPNext calls).
  - `Match_offline_says_cannot_reach_erpnext_and_keeps_the_other_tabs`.
  - `Export_writes_to_the_fixed_folder_with_the_agreed_file_name`: `"TILL2 Sales by type 2026-11-01 to 2026-11-30.xlsx"`
    under `C:\TillPOS Reports\` (the fake exporter captures it).
  - `Opening_reports_does_not_touch_the_sale` (cart and autosave unchanged).
- [ ] **Step 2: Run them to make sure they fail.**
  Run: `dotnet test TillPOS.slnx --filter FullyQualifiedName~ReportsViewModelTests`. Expected: FAIL.
- [ ] **Step 3: Implement.**
  - Queries run in `Task.Run`, with a `CancellationTokenSource` replaced on each refresh. Results are assigned on the
    dispatcher. In tests, `LoadTask` is awaited.
  - `isCash` and `isCard` come from every counter's `Modes`.
  - `departmentOf` is `Departments.Of(catalog, code)`.
  - Cache the department per item for the load.
- [ ] **Step 4: Run the tests and make sure they pass,** then the full suite.
- [ ] **Step 5: Commit** with the message `feat(tillpos): reports view model (supervisor only, background loading)`.

### Task 5: Excel export and printed summary (Printing)

**Files:**
- Modify: `tillpos/src/TillPOS.Printing/TillPOS.Printing.csproj` (add ClosedXML, latest stable)
- Create: `tillpos/src/TillPOS.Printing/ReportExcel.cs` (implements `IReportExporter`),
  `tillpos/src/TillPOS.Printing/ReportSummaryRenderer.cs`
- Modify: `tillpos/src/TillPOS.App/ReceiptOutput.cs` (implement `PrintReportSummary` with the same printer path as the shift report)
- Test: `tillpos/tests/TillPOS.Tests/Printing/ReportExportTests.cs`

**Interfaces:**
- Consumes: `IReportExporter`, `ReportExport`, `ReportSummary`, `ReportFilter`.
- Produces:
  - `ReportExcel.Save(export, folder) -> full path`. It creates the folder, writes one sheet per `Sheets` item with the filter
    lines above the header, and adds a numeric format `#,##0.00` to decimals. If the file name is already taken it adds
    `" (2)"`.
  - `ReportSummaryRenderer.Layout(...) -> IReadOnlyList<PrintLine>`, which must fit 80 mm and 58 mm paper.

- [ ] **Step 1: Write the failing tests.**
  - `Saves_xlsx_with_one_sheet_per_report_and_numbers_as_numbers`: reopen it with ClosedXML and check the sheet names, a
    numeric cell, and the filter text in A1.
  - `A_second_export_does_not_overwrite`.
  - `Summary_print_fits_both_paper_widths`.
- [ ] **Step 2: Run them to make sure they fail.**
  Run: `dotnet test TillPOS.slnx --filter FullyQualifiedName~ReportExportTests`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run the tests and make sure they pass,** then the full suite.
- [ ] **Step 5: Commit** with the message `feat(tillpos): reports Excel export and printed summary`.

### Task 6: Reports window, opening buttons, scanner routing, release

**Files:**
- Create: `tillpos/src/TillPOS.App/Dialogs/ReportsWindow.xaml` (+ `.cs`)
- Modify:
  - `WpfDialogs.cs`: `ShowReports` with a single instance; if one is open, activate it. It is non-modal with `Show()`, owned
    by the main window.
  - `MainWindow.xaml.cs`:
    - extract the end of `OnPreviewKeyDown` into `public void RouteScan(string code)` with the same branches;
    - `OnPreviewKeyDown` calls it;
    - `ReportsWindow` uses its own `ScanBuffer` and calls `((MainWindow)Owner).RouteScan(code)`, then undoes the burst in its
      focused box, as `MainWindow` does.
  - `LoginView.xaml` and `SaleView.xaml`: add a "Reports" button bound to `ReportsCommand`.
  - `AppHost.cs`: wire `ErpMatch` to `ErpMatchReader`, using the live `erp` client.
  - Version `1.7.0`; README; both START HERE guides (a "REPORTS" section).

- [ ] **Step 1: Build the window.**
  - Tabs follow the spec's order: Summary, Sales by type, By day/week/month, Cashiers, Shifts, Items, Departments, Credit
    customers, Activity, ERPNext match.
  - The filter bar sits on top with presets, from/to dates, cashier, counter, payment and group by.
  - Grids are read-only `DataGrid`s that scroll inside their own tab.
  - The ERPNext match tab has a "Check now" button.
  - The window remembers neither position nor size.
- [ ] **Step 2: Build and run the full suite.**
  Run: `dotnet build TillPOS.slnx` then `dotnet test TillPOS.slnx`. Expected: Build succeeded and all tests pass.
- [ ] **Step 3: Dev-till check** (TILLPOS_SETTINGS = `publish\dev-dayend\settings.json`):
  1. Open Reports from the sale screen with the supervisor PIN.
  2. While it is open, scan an item: it appears on the sale screen and no filter box changes. Complete a cash sale.
  3. In Reports, choose This month, then check Sales by type against the bills of the dev till.
  4. Export all to `C:\TillPOS Reports\` and open the file.
  5. Print the summary (to the receipts folder).
  6. Run Check now on the ERPNext match.
  7. Close the shift and run Day End: both reports print exactly as before. Compare them with a 1.6.1 run of the same shift
     if needed.
  8. Uploads still reach dev ERPNext.
- [ ] **Step 4: Commit** with the message `feat(tillpos): 1.7.0 - Reports window (supervisor), per-till reports, Excel, ERPNext match`.
- [ ] **Step 5: Build the packages** (`publish-release.ps1 -Version 1.7.0`, `publish-field.ps1 -Version 1.7.0 -SingleExe`) with the
  temporary credential copy, then move them to the main `publish\` folder.
