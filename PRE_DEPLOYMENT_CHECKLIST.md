# Pre-Deployment Checklist

Work remaining after Stage 13, before and during packaging. Sources: `PROJECT_STATE.md` limitation registers (Stages 5D-13) and a code check on 2026-10-06.
Tick an item only when it is built, tested and recorded in `PROJECT_STATE.md`. IDs are stable; refer to them in commits (e.g. `feat(pos): ... [UI-03]`).

Recommended order: Part A (fixes) -> Part B (missing before packaging) -> Part C (Stage 14) -> Part D (follow-ups).

---

## Part A - Fixes to previous stages

### A1. High priority - features that exist but are not connected

- [x] **FIX-01 Host the business screens in the shell** (Stages 5-11) - done 2026-10-07

  Decisions (2026-10-07, user):
  1. **DI scope per user action**: view models call `IUiActionRunner`, which opens a fresh scope per action, disposes it, logs unexpected exceptions and returns a plain message (also covers FIX-07 and the UI side of FIX-06).
  2. **Unlicensed modules**: navigation entry stays visible but locked with a plain sentence; entries the user has no permission for are hidden.
  3. **Handwritten MVVM**: one shared `ViewModelBase` / async command in `Platform.Presentation` (no new package); replaces the per-module copies.
  4. **Resources from the start**: every UI string in `.resx`, layouts safe for `FlowDirection=RightToLeft`; English only for now (prepares FIX-13).

  Findings: only PosView, ProductListView, CreateProductView have XAML; no view model is registered in DI; view models take scoped handlers directly; PosViewModel shows `ex.Message` and asks for a free-text cashier and a warehouse id; view models have no tests; no view model exists for roles/permissions or licensing.

  - [x] **FIX-01a Shell foundation** (2026-10-07)
    - [x] New `Platform.Presentation` project (net10.0, no WPF/EF): `ScreenDescriptor` (id, title resource, group, required capability, view/view-model types), `IScreenProvider`, `IUiActionRunner`, `ViewModelBase`, async commands
    - [x] Each module UI declares its screens through `IScreenProvider` (no Module.UI -> Client.Host reference, Rule 6)
    - [x] `MainWindow` becomes the shell: grouped navigation + content area; Stage 2 placeholder text removed
    - [x] Navigation filtered by permission, license-locked entries explained
    - [x] Resource (.resx) infrastructure for shell strings (`Ui:Culture` setting, RTL-ready `FlowDirection`)
    - [x] `UI.Tests` project (net10.0-windows) for view models and navigation; architecture rules ARCH-SOL-023/024 for `Platform.Presentation`
    - [x] Smoke run: first-run setup -> shell -> sign out -> sign in -> close (exit 0)
    - Carried forward: SignInWindow texts still inline (FIX-13); per-module `ViewModelBase` copies replaced in FIX-01c/d; WPF resource target moved to a shared import in FIX-01b
  - [x] **FIX-01b POS screen** (2026-10-07): host PosView; cashier = signed-in user; warehouse picker; no exception text shown; runner-based
    - [x] Resume the cashier's open till and cart after sign-out/restart (new POS reads: open session by cashier, active warehouses)
    - [x] Tests: view model (20), real offline desktop (3: sell, resume, unknown code), every screen view loads its XAML; smoke: POS entry locked on an unlicensed install
    - Carried forward: payment method / tendered amount at checkout (FIX-10); scanner (FIX-02); change-quantity and clear-cart buttons
    - **Found**: a fresh install is Unlicensed and could not be activated from the desktop -> license screen done next (user decision)
  - [x] **FIX-01c Catalog, Inventory, Sales screens** (2026-10-07)
    - [x] Products (search, create/edit with barcode, deactivate), Categories and units, Stock (overview, receive by SKU/barcode, correct with reason), Warehouses, Sales history (period, lines, takings)
    - [x] Fixed on the way: editing without cost permission erased the cost; one barcode could belong to two products
    - [x] Real exe end to end: activate -> set up -> receive -> sell by barcode -> stock and history updated
    - Carried forward: remove a barcode from a product (no command yet); export/refund in sales history (Stage 8 limits)
  - [x] **FIX-01d Back-office screens** (2026-10-07): Customers, Suppliers, Prices, Purchase orders, Cash drawer, Business overview, Audit log
    - [x] Fixed on the way: cash drawer records were attributed to whatever name the caller passed (now the signed-in user)
    - [x] Real exe: all 14 menu entries open without error once licensed
    - Decided: no standalone Payments screen (only "void" exists; belongs to checkout, FIX-10)
    - Carried forward: customer/supplier addresses and contacts (handlers exist, no screen yet)
  - [x] **FIX-01e Administration screens**
    - [x] License activation and status screen (2026-10-07, done before FIX-01c): activate / renew, shell unlocks at once; verified end to end with a real local license server
    - [x] Users, roles and permissions (2026-10-07): temporary passwords (changed at first sign-in), roles, permission ticks
    - [x] User decision: administration can never lock itself out (last user who can manage users; no self-deactivation), enforced in the handlers
    - [x] Fixed on the way: permission ticks did not work through UI Automation (screen readers)
    - Carried forward: suggest capabilities that go together (Sell needs Open/close POS sessions); rename/delete roles; change usernames
- [x] **FIX-02 Barcode scanner input** (Stage 10) - done 2026-10-08
  - [x] Forward key presses from the window to `IKeyboardInputSink` (not while a text box has the focus: the box handles the scan itself; the Enter that ends a scan is swallowed so it cannot press a focused button)
  - [x] Bind `IPOSBarcodeInput` to the POS view model (listens while the screen is shown; no cart bound during checkout/close; stops when another screen opens or on sign-out)
  - [x] Real exe: scans on the cart grid, on a focused Checkout button (no sale) and in the barcode box (added once); unknown code refused; scan on another screen ignored
  - Carried forward: a scan always adds quantity 1; physical scanner verification (MISS-07)
- [x] **FIX-03 Health confirmation after startup** (Stage 7) - done 2026-10-08
  - [x] Call `UpdateService.ConfirmHealthyAsync` after a healthy start (today an activated update would be rolled back after `MaxStartupAttempts`)
  - User decisions: confirm only updates whose version really runs in the process; healthy = host started + start screen rendered (no sign-in needed)
  - Until PKG-01 the built-in binaries run, so an activated-but-not-loaded update is still rolled back (it never ran); PKG-01's launcher must set `Updater:RunningHostVersion`
  - [ ] (Runtime loading of activated versions is Part C, PKG-01)
- [x] **FIX-04 POS -> CashManagement** (Stage 8) - done 2026-10-08
  - [x] POS records cash sales / cash refunds into the open drawer session through an optional `ICashMovementRecorder` (cash SALES; refunds: no refund flow exists in POS or Sales.Contracts yet)
  - [x] Decide: inside the checkout `IAtomicOperation` or after the commit (and document the decision) - user: INSIDE; a cash sale is refused without an open shift
  - [x] Drawer per installation: `PosCash:DrawerCode` (default MAIN); the POS screen takes the total in cash (choice/tender/split: FIX-10)
  - [x] Real exe: refused without a shift; after opening it on the Cash drawer screen the sale goes through and the drawer shows "Cash sale +5.00"
  - Carried forward: cash refunds (needs a refund flow)
- [x] **FIX-05 Audit business actions** (Stage 8) - done 2026-10-08
  - [x] Optional `IAuditRecorder` in the business modules (POS/Pricing pattern) - user: a Platform `IBusinessEventSink` instead (like security events; no module references Audit), in-memory retry buffer
  - [x] Audit at least: completed sale, refund/return, void, stock adjustment, price change, purchase receive, cash pay-in/pay-out/close (refund/return: no flow exists yet; also cash shift opened)
  - Reported after the commit (the audit log has its own connection by design), stamped with the signed-in user, written in the background
  - Carried forward: refunds/returns (need a flow); "no sale" drawer opens and catalog/purchase-order changes (not chosen); durable outbox (not chosen)

### A2. Medium priority - correctness and robustness

- [x] **FIX-06 Friendly failure messages in every hosted module** (Stage 12): Inventory, Purchasing, CashManagement, Catalog, Customers, Suppliers, Pricing, Payments translate unexpected failures into plain results, like POSService - done 2026-10-08
  - [x] Screens: every action already goes through IUiActionRunner (FIX-01); proven per module with failures injected inside SQLite (no SQL/table/exception text, nothing written)
  - [x] Module boundaries: the write contracts (stock issue/receipt, payment record/void, cash recorder) return plain failed results instead of throwing
  - [x] Real exe: category and drawer shift with the database refusing -> plain sentence; works once it accepts again
  - Carried forward: screen message is generic (does not name the action); log file to look in (MISS-05 - done 2026-10-14: `<data folder>\Logs`)
- [x] **FIX-07 One DI scope per user action in the hosted UI** (Stage 13): enforce it in the shell, or switch cross-module readers to `AsNoTracking`; add a test - done 2026-10-08
  - [x] Enforced in the shell (FIX-01 runner); a kept action scope now refuses to hand out services; readers keep tracking
  - [x] Every screen view model and the shell built from the root with scope validation on (catches indirect captures)
  - [x] Tests: stale read shown on a kept scope, fresh on the screen's next action (offline desktop); real exe: a price changed in the database file appears at the next Search
- [x] **FIX-08 Tax and discounts** (Stages 5D/8): tax rate(s), line and cart discounts; POS `Total != Subtotal`; Sales receives real tax/discount; snapshot at transaction time (rule 14) - done 2026-10-08

  Decisions (2026-10-08, user):
  1. **Prices include tax** (VAT style): the shelf price is what the customer pays; the tax inside it is shown and reported.
  2. **Tax rates live in Pricing**: named rates (e.g. Standard 14%, Zero 0%) with one default, and an optional rate per product; the till snapshots the rate on each line. Without Pricing: no tax.
  3. **Line and cart discounts** at the till, percentage or amount, behind a new permission, with a configurable maximum; a cart discount is spread over the lines; every discount is audited.
  4. **Rounding per line to 2 decimals** (half away from zero); sale totals are the sums of the rounded lines.

  Out of scope (optional Discounts & Promotions module, later): automatic promotions, coupons, buy X get Y, promotional periods, customer discounts.

  - [x] **FIX-08a Tax rates in Pricing** (2026-10-08): `TaxRate` / `ProductTaxRate` (pri_TaxRates, pri_ProductTaxRates, migration AddTaxRates), capability `pricing.tax.manage`, contract `ITaxRateResolver` (own rate -> default -> none), Tax rates screen (rates, default, change, deactivate; product rate), audited
  - [x] **FIX-08b Tax at the till and in Sales** (2026-10-08): cart lines snapshot the rate; Sales extracts tax from the gross price; cart/receipt/sale show subtotal, tax and total - one shared rule `Platform.Core.Amounts.TaxInclusiveLine` (rounded per line); pos_CartItems.TaxRate (migration AddCartItemTaxRate); receipt "incl. tax 14%" lines
  - [x] **FIX-08c Discounts at the till** (2026-10-08): line and cart discounts (percentage/amount), permission + maximum, spread over lines, audited - capability `pos.discount.give`, `PosDiscount:MaximumPercent` (default 100), migration AddDiscounts; receipt shows discount, subtotal and tax
  - [x] Real exe: STD 14% on the Tax rates screen; 4 x 2.50 with 10% on the line and 0.50 on the cart -> 8.50 incl. 1.04 tax; 90% refused above a 50% maximum; printed receipt checked
  - Carried forward: Sales history and Business overview do not show tax/discounts yet (the data is recorded); automatic promotions/coupons (optional Discounts module)
- [x] **FIX-09 Purchasing gaps** (Stage 8) - done 2026-10-08

  Decisions (2026-10-08, user):
  1. **Receive per delivery + close short**: each delivery enters a quantity per line (adding up, never above what was ordered); the order is "Partly received" until every unit arrived; a partly received order can be closed short with a reason (the rest is no longer expected).
  2. **Returns attach to a received purchase order**: return from the order's received quantities (never more than received minus earlier returns), from the order's warehouse, at its unit cost; a reason is required; stock goes out through Inventory; audited.
  3. **New capability** `purchasing.return.create` (sensitive) for supplier returns.

  - [x] **FIX-09a Partial-quantity receiving** (2026-10-08): per-line delivery quantities, statuses PartiallyReceived (5) and Closed (6), close short (capability purchasing.order.cancel), received value kept on the order; migration AddPartialReceiving backfills earlier receipts; Purchase orders screen: Received / Still due / Arrived columns, Close short (the Line total column was later dropped to make room, 09b)
    - [x] Real exe: 12 ordered, 5 then 2 arrive (8 refused: "Only 7 ... are still expected"), closed short -> stock 7, overview 8.40 received / 0.00 open; a two-line order with one line complete and one partly
  - [x] **FIX-09b Supplier returns** (2026-10-08): `SupplierReturn` (pur_SupplierReturns / pur_SupplierReturnLines, migration AddSupplierReturns), ReturnedQuantity per order line, ReturnToSupplier through Inventory's IStockIssueService in one transaction (ARCH-RES-004), audited supplier-return.created, capability purchasing.return.create; screen: Returned column, return the selected line with a reason, the order's returns listed
    - [x] Real exe (database upgraded in place from 09a): 2 of 6 received juice returned (4.00), 5 more refused ("Only 4 ... received 6, already returned 2"), 1 water returned from the closed-short order; stock 30 / 4; audit entry with the reason
    - Found: an administrator created before a capability existed does not hold it (first-run setup grants the capabilities of that moment); the new permission had to be ticked on Roles and permissions - flagged as a separate task
    - Carried forward: supplier credit / refund money (no payables in Purchasing); returns are not in the Business overview; a return of several lines at once exists in the command but the screen returns one line at a time
- [x] **FIX-10 POS split payments** (Stage 8): offer the split payments the Payments API already supports - done 2026-10-09

  Decisions (2026-10-09, user):
  1. **Add parts, then finish**: the cashier adds payment parts (cash, card, other) and sees what is still due; Checkout is enabled once the parts cover the total; every part is recorded in the one checkout transaction. Parts live on the screen only (a resumed cart's parts are entered again). No parts = the whole total in cash, as before.
  2. **Only cash gives change**: card/other parts never exceed what is due; a cash part may be tendered above what it pays (the change is shown and printed); only the cash kept goes into the drawer shift; any cash part needs an open shift.
  3. **Optional note**: card parts take an optional note (e.g. approval code); "Other" needs a description; nothing is sent anywhere (no terminal integration).

  - [x] IPOSService.CheckoutWithPaymentsAsync (POSPaymentRequest +Amount; POSCheckoutResult +PaymentIds); the checkout checks the parts before anything is written (amounts > 0 with 2 decimals, add up exactly to the total, tendered only for cash and not below its part, Other described)
  - [x] Receipt: one line per part, then tendered and change for the cash (ReceiptDocument.Payments); the audit entry names the parts ("paid by card 5.00 + cash 2.50")
  - [x] POS screen: Pay with / Amount / Note / Add payment, the parts with Remove, Still due and Change; a cart change clears the parts
  - [x] Real exe: 3 x 2.50 paid card 5.00 (approval 4711) + cash 10.00 -> change 7.50, drawer 50 -> 52.50, printed receipt shows both parts; a card part above what is due refused; a sale without parts still cash
  - Carried forward: parts of an open cart are not kept across sign-out/restart (decided); refunds to the original methods (no refund flow yet)
- [x] **FIX-11 Customer on a sale** (Stage 8): a sale can carry an optional customer - done 2026-10-09

  Decisions (2026-10-09, user):
  1. **Anyone who sells** (pos.sale.create) can find an existing active customer by code, name or phone and attach them; the till shows code and name only, never e-mail, phone or addresses (Stage 11: cashiers do not read customer records).
  2. **Pick existing only**: customers are created on the Customers screen, not at the till.
  3. **Shown in Sales history**: a Customer column and the selected sale's customer (the code/name snapshot taken at the sale).

  - [x] Sales: `Sale.CustomerId/Code/Name` snapshot (AssignCustomer on a draft), ISalesService.CreateSaleAsync(customer:), SaleCustomer, SaleSummaryResult +CustomerId/Name, migration AddSaleCustomer
  - [x] POS: the cart keeps the chosen customer (resumed with the till), IPOSService.FindCustomersAsync / SetCustomerAsync through the OPTIONAL Customers contracts, checkout hands the snapshot to Sales, migration AddCartCustomer
  - [x] Screens: Customer row on the POS screen (find, choose among several, remove); Sales history Customer column and detail
  - [x] Real exe: two customers created, "jan" offers both, Jane Doe chosen, the till restarted with her still on the cart, sold; Sales history shows "C-001 Jane Doe"; older sales unchanged after the upgrade
  - Carried forward: customer on the receipt and in the audit entry (not chosen); a customer's purchase history / reports by customer; customer pricing (optional Discounts module)
- [x] **FIX-12 Sales report limit** (Stage 8): Sales.Contracts exposes a ranged query so the report no longer stops at 2000 sales - done 2026-10-09
  - [x] `ISalesReader.GetCompletedBetweenAsync(fromUtc, toUtc)` - every completed sale of the range, oldest first, no count limit (index on sal_Sales.CompletedAt, migration AddSaleCompletedAtIndex); the sales report and the Business overview use it (IsTruncated is always false now)
  - [x] The daily breakdown uses the shop's local calendar days (the computer's time zone, daylight saving included, through TimeProvider); the overview lists every day of the period again
  - [x] Real exe (Egypt, UTC+3 in October): a sale at 23:30 local on 8 Oct and one at 00:30 local on 9 Oct (21:30 UTC on 8 Oct) -> 8 Oct 1 sale 7.50, 9 Oct 2 sales 7.50 (UTC days would have put 10.00 on 8 Oct)
  - Not chosen: a time-zone setting separate from the computer's (the till runs in the shop); Sales history still lists at most 1000 sales per period (a screen list, its totals are of what it shows)
- [x] **FIX-13 Arabic / non-ASCII support** (Stage 10) - done 2026-10-09

  Decisions (2026-10-09, user):
  1. **Screens now, messages later**: every screen text (resources + the sign-in window) in Arabic with right-to-left layout checked screen by screen; the sentences business rules return stay English for now (a follow-up item).
  2. **Claude drafts the Arabic, the user reviews**: Modern Standard Arabic for every string, with a list of uncertain terms.
  3. **Language per user**: each user chooses Arabic or English; the screens switch at that user's sign-in; the sign-in window follows the installation default.
  4. **Receipts with Arabic print as a picture** (rendered with a Windows font, ESC/POS GS v 0); ASCII receipts stay text.

  - [x] **FIX-13a Receipts as a picture** (2026-10-09): `IReceiptImageRenderer` (Platform hardware abstraction) implemented by the desktop with WPF (Arial; Arabic shaped and right-aligned, amounts at the right edge); the ESC/POS formatter lays the receipt out as lines and sends them as text or, when a text needs more than ASCII, as a raster picture in 128-row bands; printer settings `PrintAsImage` (Auto | Always | Never) and `DotsPerLine` (576 / 384); a renderer failure falls back to text
    - [x] Real exe: a product named "مياه معدنية ١٫٥ لتر" sold with an English one -> the receipt file holds a 576 x 456 picture; decoded, the Arabic name is joined and right-aligned, totals and labels unchanged
    - Carried forward: receipt labels (Receipt, TOTAL, Change ...) stay English until the receipt follows a language (with FIX-13b/c or later)
  - [x] **FIX-13b Language per user** (2026-10-09): `User.Language` (migration AddUserLanguage), SetUserLanguage (own language for everyone, another user's with users.manage) and GetUserLanguage; `DesktopSession`: the start screen in the installation's language, the shell opened in the signed-in user's language (a new shell window per sign-in or language change); language chooser in the shell header and on the Users screen; sign-in window texts in SignInText.resx
    - [x] Found in the real exe and fixed: .NET restores the thread culture when an async method that changed it returns, so screens opened later read the old language - the display language now lives in `UiCulture.Current` and in every resource class; numbers and dates keep the installation's format
    - [x] Real exe: Arabic chosen in the header -> the shell reopens right to left; sign-out -> the start screen in English; sign-in -> right to left again; English chosen -> left to right
    - Note for screenshots: PrintWindow of a right-to-left window is mirrored (flip it to see the screen)
  - [x] **FIX-13c Arabic translations** (2026-10-09): all 524 screen texts in 16 `*.ar.resx` files (Modern Standard Arabic, drafted by Claude - to be reviewed by the user, see PROJECT_STATE "FIX-13c Summary" for the terms to check); a test keeps every text translated with the same placeholders
    - [x] Real exe: all 17 screens opened in Arabic and checked right to left; fixed on the way: the license state in the status bar was not translated; the signed-in name and a user's heading lost their closing parenthesis (a left-to-right mark keeps it); phone numbers showed their digit groups reversed (left-to-right mark in the grids, phone/e-mail boxes typed left to right); the POS discount row and the Users search row now wrap instead of running off the screen
    - Carried forward (user decision): the sentences that business rules return (refusals, errors, audit summaries) and the permission names/descriptions on the Roles screen stay English - a follow-up item; receipt labels stay English

### A3. Low priority - documentation

- [x] **FIX-14** `PROJECT_STATE.md` "Next Task" still says the desktop has no sign-in screen (stale since the Stage 11 review) - done 2026-10-10: "Next Task" now points to Part B and describes the desktop as it is; the stale "no user-administration / license-activation screen" gap removed
- [x] **FIX-15** `PROJECT_STATE.md` stage-status table stops at Stage 11; add Stages 12 and 13 - done 2026-10-10: rows for Stages 12, 13, the pre-deployment work and Stage 14 (not started)

---

## Part B - Missing before the packaging stage

- [ ] **MISS-01 Usable UI layer** - covered by FIX-01, FIX-02, FIX-06, FIX-07, plus an update notification in the shell
- [ ] **MISS-02 Module wiring** - covered by FIX-04, FIX-05, FIX-11
- [ ] **MISS-03 Tax and discounts** - covered by FIX-08
- [x] **MISS-04 Client backup module** (Stages 9/11) - complete 2026-10-12 (MISS-04a..04f)
  - [x] Design first: encryption and key management (who holds the key, recovery, rotation) - approve before building. Draft: `MISS-04_BACKUP_DESIGN.md`
    Decisions (2026-10-10, user): 1. recovery code held by the shop PLUS vendor escrow; 2. only cloud backups are encrypted, local backups are plain SQLite files (lost-USB risk accepted, shown on screen);
    3. local backup and restore in `Client.Backup` for every shop, cloud in a paid optional `CloudBackup` module (license module `cloud-backup`); 4. a separate sensitive `backup.configure` permission.
    5. escrow mechanism of design section 5B approved; 6. cloud token typed in by the owner; 7. no backup trigger on shift close. Design APPROVED 2026-10-10; build order MISS-04a..f (design section 11).
  - [x] **MISS-04a** `Client.Backup` core (2026-10-10): local backup to a folder, verify, history, settings, retention, backup.* capabilities
  - [x] `CloudBackup` optional module with `IBackupClient` / HTTP client to BackupServer.Api (MISS-04e1..e3, 2026-10-11)
    - [x] **MISS-04e1** encrypted format library `Security.BackupEnvelope` (2026-10-10): recovery code, shop key, `.gpbak`, escrow slot
    - [x] **MISS-04e2** CloudBackup module (2026-10-10): key ring, access key, encrypted copy of each backup into an outbox, HTTP client, background upload with retry
    - [x] **MISS-04e3** Cloud backup screen (2026-10-11): recovery code, access key, cloud list, restore from the cloud; end to end against the real AdminPortal/License/Backup servers
    - [x] **MISS-04f** vendor escrow tool and restore with a one-time restore key (2026-10-12): "Ask the vendor to recover this backup" makes a recovery request; AdminPortal approves it after the written identity check (slot compared with the stored backup, audited); the offline `tools/BackupEscrowRecovery` (escrow private key in the vendor-only `Security.BackupEnvelope.Recovery`) issues a restore key sealed to the PC that asked; pasted on that PC it goes through the local restore; afterwards a new recovery code is asked for. Decisions 9-11 in `MISS-04_BACKUP_DESIGN.md` section 12
  - [x] Capabilities `backup.create` / `backup.restore` / `backup.delete` (+ `backup.configure`) declared and enforced (MISS-04a; restore is enforced when it is built in 04b)
  - [x] Local backup (to a folder / USB) for shops without internet (MISS-04a; the screen is 04d)
  - [x] **MISS-04b** Restore flow (database not in use during restore) (2026-10-10): prepare/confirm while running, swap at the next start before the database opens, before-restore copy kept and listed
  - [x] **MISS-04d** Backup screen (2026-10-10): status, back up now, check, list, restore with a confirming sentence and "Restart now", restore from a file, delete asked first, settings; English + Arabic
  - [x] **MISS-04c** Scheduling (2026-10-10): daily at a set time while the application runs, catch-up after a missed time, 30-minute retry pause, shell notice when a backup fails or no folder is chosen
- [x] **MISS-05 Log file and crash reports** (Stage 12) - done 2026-10-14. Decisions (user): crash reports kept locally + a support file the owner sends (no upload); logs next to the database, 14 days; "never log a secret" rule plus masking in the writer; new sensitive capability `support.export`
  - [x] Rolling log file under LocalAppData (no secrets): `<data folder>\Logs\genericpos-yyyyMMdd.log` (the default data folder is under LocalAppData), 10 MB parts, 14 days, 100 MB in total, secrets masked (`Client.Diagnostics`)
  - [x] Unhandled-exception crash report collection: screen thread, background threads, unobserved tasks and startup failures; `Logs\crash\`; status-bar notice; Administration > Support saves a support file (.zip of logs and crash reports, never the database)
- [x] **MISS-06 Testing** - done 2026-10-14. Decisions (user): opt-in C# end-to-end project on the real executable, shop set up through the screens, receipt decoded from an ESC/POS file; in-process soak (opt-in full run + smoke in the suite); fix the drawer slowdown now; no WAL for now; speed hard on trends, p50/p95 reported
  - [x] UI-automated business workflow (sign in -> scan -> sell -> receipt -> close shift) on the real executable: `tests/EndToEnd.Tests` (GENERICPOS_E2E=1) - first run, activation, catalog, stock, shift, two scans, cash with change, receipt checked, Sales history, stock, shift closed with no difference, clean exit; found receipts printed in UTC (fixed)
  - [x] Load / soak test (e.g. a full day of sales; many sales per minute): `SoakTests` - 1,500 sales + a 5-minute burst at 120 per minute (GENERICPOS_SOAK=1), 200-sale smoke in the suite; found cash sales slowing down as the drawer shift grows (fixed: the shift keeps its movement total, migration + unique index)
- [ ] **MISS-07 Physical device verification** (Stage 10). Decisions (user 2026-10-14): USB printers with the Windows driver + network printers; no scale now; no device available yet (device check written for the user); a Devices screen; reprint from the till only. Plan 07a-07d
  - [x] Choose the supported printer, scanner, cash drawer (and scale if needed): ESC/POS receipt printers by USB (Windows driver) or network, the drawer through the printer, keyboard-mode scanners, ZPL label printers; no scale for now
  - [x] Windows spooler / driver printing adapter if the chosen printer needs it: **MISS-07a** (2026-10-14) `EscPosWindows` / `ZplWindows` - RAW jobs through the Windows print queue, refused in plain words when the queue is offline, out of paper, jammed, open or paused
  - [x] Serial/USB transports if needed: USB through the Windows driver (07a); serial not needed (user decision)
  - [x] **MISS-07b** Devices screen (2026-10-14): Administration > Devices - choose the printer from the Windows list or a network address, test receipt, open the drawer, test label, scanner test; settings kept in `local-settings.json` next to the database, applied after "Restart now"
  - [x] **MISS-07c** Receipts printed again (2026-10-14): on the till, "Print the receipt again" for the last sale and "Recent sales..." (today and yesterday) - marked as a copy, with the recorded payments, audited; needs `pos.receipt.reprint`
  - [x] **MISS-07d** Device check for the user (2026-10-14): `MISS-07_DEVICE_CHECK.md` - setup, the check per device with expected results, the failure campaign F1-F12, what to send back; found and fixed: receipt pictures too wide for 58 mm paper; found, not built: no screen prints product labels
  - [ ] Device check run by the user on the real devices (results sent back)
  - [ ] Device failure campaign (unplug during a sale, paper out, etc.): written as F1-F12 in `MISS-07_DEVICE_CHECK.md`, to be run with the devices
- [x] **MISS-08 UI redesign** (added by the user 2026-10-15): change and redesign the desktop user interface before packaging (the installer, screenshots and the user's guide follow the final look) - paused 2026-10-15 for MISS-09, resumed the same day with the Matjar brand. Plan 08a theme and shell, 08b touch till, 08c the other screens and Arabic, 08d dark theme
  - [ ] Decisions to settle with the user before building: the look (colours, light/dark, fonts), the layout of the shell (navigation, header, status bar), which screens change first (the till first?), touch-screen use at the till, any reference design or examples
    - [x] Direction chosen (user 2026-10-15): **A - clean white with a side menu** (white surfaces, a light-gray side menu with the open screen marked, one accent colour, a light status bar) - chosen from three drawn examples (A side menu, B top menu bar, C soft gray cards with big buttons)
    - [x] Accent colour **blue**; the till is used on a **touch screen** (larger controls on the till only, other screens normal size) (user 2026-10-15)
    - [x] **Dark theme within MISS-08** (user 2026-10-15): built on the same theme names after the light one; chosen **per user, following the Windows light/dark setting until the user picks Light or Dark** (kept with the user, like the language); printed receipts stay black on white
    - [x] Approval of the drawn examples (owner 2026-10-17, from drawn options): list screens with **actions on each row** (Edit, the rest behind "..."), the **editor in a panel beside the list**, settings in **two columns of white boxes**; the main action of a screen by its title; the pilot (Products, Backup) approved on the real application before the rest
  - [x] **MISS-08a** (2026-10-15) A shared style for every screen: `Client.Desktop/Themes` (Light / Dark colour sets with the same names, Controls.xaml for the look of every control), every view moved to it
  - [x] Colours only through theme names (DynamicResource), never written in a view (ARCH-UI-001/002)
  - [x] The dark theme: a second colour set on the same names, checked for readable contrast; the Light / Dark / Windows choice next to the language (MISS-08d: a sun / moon button by the language)
  - [x] The shell redesigned (MISS-08a): white header with the Matjar logo, light side menu with the open screen marked, light status bar; sign-in as a white card with the logo
  - [x] **MISS-08b** The till for touch (2026-10-15): large scan box, rows and buttons, the totals, payment, change and Checkout fixed on the end side; drop-down lists rounded like the text boxes (owner's request); text-box hints
  - [x] **MISS-08c** The other screens to the drawn patterns (title and main action, search, plain table; settings in white boxes) and the whole application checked in Arabic, the till included (2026-10-17; all 22 screens and the new panels shot in English and Arabic for the owner's review)
  - [x] **MISS-08d** The dark theme and the Light / Dark / Windows choice per user (2026-10-17)
    - [x] Decisions (owner 2026-10-17, from drawn options): the choice is a **sun / moon button in the header with a small menu** (Like Windows / Light / Dark); the sign-in and first-run window **follows Windows**; a change of the Windows setting applies **at the next sign-in** (a choice made in the menu applies at once)
  - [x] Every screen moved to the new look, in English and Arabic (right-to-left), at the usual screen sizes (MISS-08c, 08d)
  - [x] Kept working: AutomationIds stay stable (UI tests and the end-to-end test drive them), all texts stay in .resx, the generic XAML / Arabic-twin checks pass
  - [x] Checked on the real executable with screenshots of every screen (English and Arabic, light and dark) for the user's review

- [ ] **MISS-09 Product name, brand identity, logo and colours** (added by the user 2026-10-15; taken BEFORE MISS-08 at the user's request): the product has no name, brand or logo yet ("GenericPOS" / "Generic POS Platform" is a working name). Brief (user 2026-10-15): Arabic and English markets from the start, any small business, a PREMIUM feeling; name suggestions of every kind shown to choose from
  - [x] Name chosen (user 2026-10-15): **Matjar / متجر** ("store") - from two rounds of drawn suggestions; a common Arabic word, so a trademark / name check by the user (and possibly a short tag or distinctive spelling) is still advised before the installer
  - [ ] The name shown everywhere (window title, the shell header, the sign-in screen, receipts' footer if wanted, the installer, the shortcut GenericPOS.exe and the Windows "Apps" list)
  - [x] Logo concept chosen (user 2026-10-15): **mix A** - a rounded square frame holding the Arabic م with a gold dot beneath it, followed by the name in both scripts (متجر above, MATJAR in spaced serif capitals below); the app icon is the framed م with the gold dot on the brand colour. Chosen from three concepts and five mixes of concepts 2 (bilingual monogram) and 3 (Arabic word with a gold dot)
  - [x] Final logo files (2026-10-15): `branding/matjar-logo.svg` and `matjar-logo-dark.svg`, `matjar-icon.svg`, `matjar.ico` (16-256 px, each size drawn for itself) and PNGs; texts in the SVGs use Windows fonts - outlines by a designer for print
  - [x] Brand colours chosen (user 2026-10-15): **palette 2, Emerald and sand** - emerald `#0F5132` brand, sand `#C8A96A` rare highlight, action/Checkout `#0F7A4F`; dark theme values set and contrast-checked (sand never as text; dark text on the dark action green; a deeper dark Checkout). MISS-08 uses emerald instead of the blue chosen before
  - [x] Brand sheet `branding/BRAND.md` (2026-10-15): name in both scripts, logo files and rules, colour roles for light and dark with contrast figures, type
  - [x] Brand applied in the application (MISS-08a, 2026-10-15): window titles Matjar / متجر, the logo in the header, the sign-in and the welcome page, the Matjar icon on Client.Desktop.exe and GenericPOS.exe; renaming the executables waits for the installer (PKG-03)
  - [ ] Put the name and logo in one place (resources) so a later rename is one change; decide whether the executable / install folder names follow it (before PKG-03, the installer)

### B-extra. Added after the feature review (user 2026-10-19)

Found by a review of the whole product against small-shop POS products and the region's tax rules (web search 2026-10-19), plus the user's own requests. Suggested order: MISS-10, MISS-11 (Egypt, then Saudi Arabia), MISS-12, MISS-14, MISS-13, then MISS-15..MISS-17; MISS-18 before the installer (PKG-03) and the vendor's licence setup.

- [x] **MISS-10 Returns and refunds at the till** (gap since FIX-04): return items of a past sale (whole or part), found by its receipt or from Sales history; the money back by the way it was paid (cash out of the drawer, card), the items back into stock, a return receipt printed; who may refund is a permission (sensitive, audited); a reason for each return; Sales history and the reports show returns
  - [x] Decisions (owner 2026-10-19, from a drawn flow): a return starts from a **"Return..." button on the till** (scan or type the receipt number) **and from Sales history** (the sale's "..." menu), both opening the same return panel; **only against a recorded sale** (no receipt needed if the sale is found; never a return without a sale - Egypt's e-receipt needs the reference); the **cashier chooses how the money goes back** (cash from the drawer or card) whatever was paid; **store credit later**, with MISS-12; a **time limit as a setting, default 14 days** - after it only a sensitive, audited **"late returns" permission** may accept; returned items **back to stock or written off as damaged, chosen per line**; **anyone who can sell may refund** (every refund audited); a **reason is required** and a **return receipt (RETURN) is always printed**
  - [x] **MISS-10a** The return itself (Sales, Inventory, Cash, Payments): a return recorded against its sale (quantities never above what was sold minus earlier returns), in one transaction with the stock back in or written off, the cash refund out of the drawer or the card refund recorded, audited; the time-limit setting and the late-returns permission
  - [x] **MISS-10b** The screens: the till's "Return..." (receipt number or scan), Sales history's "Return", the return panel (lines, quantity, back to stock / damaged, reason, refund method, total)
  - [x] **MISS-10c** The return receipt printed, returns shown in Sales history, the cash drawer and the Business overview (takings net of refunds)
- [ ] **MISS-11 Electronic receipts for the tax authority** (legal; may block selling in a country): every sale reported to the tax authority's system, the receipt carrying the authority's QR code; works offline and sends what waits when the connection is back. Plan: `MISS-11_E_RECEIPTS_PLAN.md`
  - [x] Decision (owner 2026-10-19): Matjar is sold in **both Egypt and Saudi Arabia** - the ETA B2C e-receipt and ZATCA phase 2 are both in scope
  - [x] Open questions settled (owner 2026-10-19): **Egypt first** (11c) then Saudi (11d); **shop sales only** (B2B tax invoices later, LATER-11); test accounts arranged **before 11f** (build against the published specifications first); **MISS-10 first**; a **tax adviser** in each country reviews before selling
  - [x] **MISS-11a** Shared fiscal core: a Fiscal module (licensed per country), country choice, shop tax details, a chain and counter per till, the fiscal document stored in the sale's transaction, an outbox sender with retries, states and warnings, the Fiscal screen
  - [x] **MISS-11b** Product and tax codes from the authorities (Egypt GS1/EGS item codes and units; Saudi VAT categories), with a check that lists what is missing
  - [x] **MISS-11c** Egypt - ETA e-receipt (first): the receipt JSON, the UUID chain per POS, the QR on the receipt, POS registration (client ID/secret, token), batch submission within 24 hours and its status, late submission; tested on ETA's pre-production *(built 2026-10-21 against the ETA SDK; the pre-production run is part of 11f)*
  - [x] **MISS-11d** Saudi Arabia - ZATCA phase 2: simplified invoices as signed UBL XML, ICV/PIH chain, the 9-field QR on the receipt, onboarding of each till (OTP, CSR, compliance CSID, checks, production CSID, renewal), reporting within 24 hours; tested on ZATCA's simulation *(built 2026-10-28 and checked against ZATCA's developer sandbox; the simulation run with a real account is part of 11f)*
  - [x] **MISS-11e** Fiscal returns / credit notes for MISS-10's returns in both countries *(2026-10-28: Saudi credit notes since 11d-1; Egypt's Return Receipt Without Reference for sales made before e-receipts)*
  - [ ] **MISS-11f** Release check: a real run in both test environments, a tax adviser's review in each country, the owner's guide for registering a shop and its tills
- [ ] **MISS-12 Selling on credit (آجل)** (user 2026-10-19: the shop's customer can buy on credit): a sale (whole or part) charged to a customer's account at checkout; each customer's balance, a credit limit, payments collected later (cash or card) recorded against the balance; a statement per customer (sales, payments, balance) printable; who may sell on credit is a permission; the Customers screen and the till show the balance
  - [x] Decisions (owner 2026-12-07): a **credit limit set per customer** - no credit until a manager sets one; going over it needs a sensitive, audited **"over the limit" permission**; payments collected later **at the till ("Receive payment...", cash into the drawer, a payment receipt) and on the Customers screen** (also bank transfer); a **return of a credit sale lowers what is owed first** - only the part already paid can go back in cash or card; **money can stay on the account** (overpayment, return, deposit) and is **spent at the till ("From account")** - this closes MISS-10's "store credit later"; **days to pay per customer (default 30)** with an overdue list on the Customers screen and a warning at the till; the **statement printed both ways** - short on the receipt printer at the till, full A4 / PDF from the Customers screen; an **opening balance** per customer for shops leaving a paper notebook (once, audited, first line of the statement); the **credit receipt shows the amount on account, the new balance and a signature line**
  - [x] Settled without asking (follow earlier decisions): a module of its own (customer accounts; its package decided in MISS-18), Customers stays identity-only; "Sell on credit" is a permission per role (the checklist's wording), receiving a payment at the till is allowed to anyone who can sell (as refunds in MISS-10), changing limits, days to pay and opening balances needs a manager's permission; customers are still not created at the till (FIX-11) - a new customer needs a limit from a manager anyway; payments go against the balance, the oldest charges counted paid first for the overdue check
  - [ ] **MISS-12a** The account itself (new module): one account per customer - limit, days to pay, opening balance, entries (sale on account, payment, return to account, deposit, opening), the balance and what is overdue; contracts for POS and the Customers screen; capabilities; audited
  - [ ] **MISS-12b** The till: "On account" as a payment (alone or part of a split; a customer must be attached; limit and overdue checks), "From account" while there is money on it, "Receive payment..." (cash into the drawer's shift), returns of a credit sale to the account first - all in the checkout / refund transaction; the receipts (balance + signature, the payment receipt); the attached customer's balance shown; the e-receipt's payment method for "on account" in Egypt and Saudi Arabia *(to check with the tax advisers in 11f)*
  - [ ] **MISS-12c** The Customers screen: balance and overdue columns, the account beside the list (limit, days to pay, opening balance, receive payment, deposit, the statement on screen), the overdue list; Sales history and the Business overview show sales on account apart from money taken
  - [ ] **MISS-12d** Statements printed: short on the receipt printer at the till, full A4 / PDF from the Customers screen (A4 printing is new in the platform, reusable for later reports)
- [ ] **MISS-13 Accounting-lite** (a paid module; full double-entry accounting stays out): expenses by category (rent, salaries, electricity...), supplier balances (what is owed from purchase orders) and payments to suppliers, profit by day and month (sales minus the cost of what was sold minus expenses - the cost price is already kept), an export (CSV / Excel) for the shop's accountant
- [ ] **MISS-14 The till redesigned, with search suggestions, frequent sellers and low-stock warnings** (user 2026-10-19)
  - [ ] Search as you type: typing in the till's search box shows a drop-down of matching products (name, SKU, barcode; similar spellings too) while typing, with a short pause before searching (debounce) so it stays fast; choosing one adds it; the scanner keeps working as before
  - [ ] A section of frequent sellers on the till (the most sold products, touch-sized buttons) to add them with one tap
  - [ ] Low-stock warning: when a product that is almost out of stock is found or added at the till, a short notice (toast) says so with the quantity left
  - [ ] The Stock screen gets a "Running low" section listing those products with what is left
  - [ ] Decisions to settle with the user first: the new till layout (drawn options), what "almost out of stock" means (one shop-wide number, or a reorder level per product), how "frequent" is counted (last 30 days, all time) and how many products are shown
- [ ] **MISS-15 Barcode and price labels** (gap found in MISS-07d): choose products (or a received purchase order) and print shelf / product labels with name, price and barcode on the label printer already set up on the Devices screen
- [ ] **MISS-16 Import products from Excel / CSV**: a new shop loads its products (and opening stock) from a file instead of typing them; a preview shows what will be added and what is wrong before anything is saved
- [ ] **MISS-17 End-of-day report**: printed when a till shift is closed - sales by payment method, discounts, refunds, cash in and out, expected and counted cash, the difference
- [ ] **MISS-18 Draw up the packages** (user 2026-10-19): which modules make up each package sold (for example a basic till, a shop, a shop with purchasing and accounting), what each costs, and what is extra (cloud backup, e-receipts); the licence server's modules and features follow it; before the installer (PKG-03)

---

## Part C - Stage 14: Packaging & Deployment

- [x] **PKG-01 Launcher** (2026-10-14): starts the ACTIVE core version; ModuleHost loads modules from the updater's deployment directories (runtime adoption of updates, deferred since Stage 7). Decisions (user 2026-10-14): an assembled folder (core + active modules laid over it), a small GenericPOS.exe replaced only by the installer, "Restart now" offered once an update is activated
  - [x] **PKG-01a** The launcher GenericPOS.exe (2026-10-14): starts the installed application, an activated core, or an assembled folder; a module may replace only its own files; an update that never starts is held back after the application's chances
  - [x] **PKG-01b** The application side (2026-10-14): restart through the launcher, "Restart now" in the status bar, Administration > Updates (versions, check and install, install from a file, go back, restart); a real POS update installed, run, confirmed and rolled back on the real executable
- [ ] **PKG-02 `IModuleMigrator`** implemented in the business modules (pre-activation migration really runs)
- [ ] **PKG-03 Installer** (MSIX or WiX/Inno): install, upgrade, uninstall (uninstall never deletes business data - rule 10)
- [ ] **PKG-04 Code signing**: Authenticode-signed binaries and installer
- [ ] **PKG-05 Trusted public keys** moved from editable configuration into the signed binary (Stage 11 register)
- [ ] **PKG-06 CLI wrappers** for `ModulePackager` and `UpdatePublisher`; a documented release procedure
- [ ] **PKG-07 Server deployment**
  - [ ] TLS termination and forwarded headers behind a reverse proxy
  - [ ] Throttling behind a proxy (per real client address)
  - [ ] Server database choice (SQLite single node vs another provider for multi-node)
  - [ ] Backup/package storage location and retention
- [ ] **PKG-08 AdminPortal browser UI** (optional; today it is an API only)

---

## Part D - Follow-ups (after packaging / Stage 15)

- [ ] **LATER-01** Installation device binding (key pair proven at license renewal)
- [ ] **LATER-02** Automatic background license renewal
- [ ] **LATER-03** Admin authentication: per-admin accounts/roles, key rotation, 2FA (replace static API keys)
- [ ] **LATER-04** Activation-key brute-force protection, installation transfer flow
- [ ] **LATER-05** Update server: staged rollout / release channels, delta packages
- [ ] **LATER-06** Receipt graphics (logo, barcode), customer display
- [ ] **LATER-07** Reporting: export (CSV/PDF), scheduling
- [ ] **LATER-08** Stage 15 production readiness
- [ ] **LATER-09** Loyalty points, promotions and coupons (the optional Discounts module set aside in FIX-08)
- [ ] **LATER-10** Weighing-scale barcodes (price or weight inside the barcode) and scale connection ("no scale now", MISS-07)
- [ ] **LATER-11** Full tax invoices to businesses (B2B): Egypt's e-invoice and Saudi Arabia's standard tax invoice with clearance (MISS-11 covers shop sales only, owner 2026-10-19)

---

## Progress log

| Date | Item(s) | Commit(s) | Notes |
|---|---|---|---|
| 2026-10-07 | FIX-01 plan | f6ab63d | Decisions recorded |
| 2026-10-07 | FIX-01a | c4fceab | Shell foundation; 2343 tests, 0 warnings, 122 projects |
| 2026-10-07 | FIX-01b | 43b0cf7 | POS screen; 2370 tests, 0 warnings |
| 2026-10-07 | FIX-01e (license) | 79cb067 | License screen; 2378 tests, 0 warnings; real end-to-end activation |
| 2026-10-07 | FIX-01c | c2cc6f8, a36467d, 2cddbad | Catalog, Inventory, Sales screens; 2 defects fixed; 2409 tests, 0 warnings |
| 2026-10-07 | FIX-01d | 03e5399, b2cad75, 9dd8cac, 50a2307, db4fb2a, 1a7fd78 | Stage 8 back-office screens; cash actor defect fixed; 2423 tests, 0 warnings |
| 2026-10-07 | FIX-01e (users) | 3abdef0 | Users, roles and permissions screens; lock-out rule; FIX-01 complete; 2431 tests, 0 warnings |
| 2026-10-08 | FIX-02 | 4b94f7e | Barcode scanner input; 2453 tests, 0 warnings; real exe with a keyboard-wedge scanner |
| 2026-10-08 | FIX-03 | 061e377 | Healthy-start confirmation of updates that really run; 2463 tests, 0 warnings; real exe |
| 2026-10-08 | FIX-04 | 6896931 | POS cash sales into the open drawer shift (inside the transaction); 2472 tests, 0 warnings; real exe |
| 2026-10-08 | FIX-05 | b0a5634 | Business actions in the audit log (Platform event sink, background write, retry buffer); 2482 tests, 0 warnings; real exe |
| 2026-10-08 | FIX-06 | 3f36a0c | Plain failure messages at module boundaries; per-module screen proof; 2492 tests, 0 warnings; real exe |
| 2026-10-08 | FIX-07 | 9429ae3 | One DI scope per action enforced and tested; 2498 tests, 0 warnings; real exe |
| 2026-10-08 | FIX-08 plan, FIX-08a | e6e9ee1 | Decisions recorded; tax rates in Pricing + Tax rates screen; 2512 tests, 0 warnings |
| 2026-10-08 | FIX-08b | 787737b | Tax at the till and in Sales (prices include tax, one shared line rule); 2526 tests, 0 warnings |
| 2026-10-08 | FIX-08c | 0f749f8 | Discounts at the till; FIX-08 complete; 2543 tests, 0 warnings; real exe with a printed receipt |
| 2026-10-08 | FIX-09 plan, FIX-09a | a1d02f8 | Decisions recorded; part deliveries and closing short; 2555 tests, 0 warnings; real exe |
| 2026-10-08 | FIX-09b | 2b1ccec | Supplier returns; FIX-09 complete; 2564 tests, 0 warnings; real exe with an in-place database upgrade |
| 2026-10-09 | FIX-10 | 50089d2 | Decisions recorded; split payments at the till; 2575 tests, 0 warnings; real exe with a printed receipt |
| 2026-10-09 | FIX-11 | 18d25ef | Decisions recorded; an optional customer on a sale; 2587 tests, 0 warnings; real exe with an in-place upgrade |
| 2026-10-09 | FIX-12 | b87b317 | Ranged completed-sales read (no 2000 cap), local-day breakdown; 2589 tests, 0 warnings; real exe across local midnight |
| 2026-10-09 | FIX-13 plan, FIX-13a | 4c978ef | Decisions recorded; receipts with Arabic printed as a picture; 2605 tests, 0 warnings; real exe receipt decoded |
| 2026-10-09 | FIX-13b | 3d8063e | Language per user, sign-in texts in resources, display language independent of the thread culture; 2619 tests, 0 warnings; real exe |
| 2026-10-09 | FIX-13c | 22d55cf | Arabic translations of every screen text, right-to-left fixes; FIX-13 complete; 2636 tests, 0 warnings; real exe, 17 screens checked |
| 2026-10-10 | FIX-14, FIX-15 | 980066e | PROJECT_STATE.md brought up to date (Next Task, stage table); Part A complete |
| 2026-10-10 | MISS-04 design | 7decb78, a58bef1 | Design drafted, all decisions made and approved |
| 2026-10-10 | MISS-04a | a58bef1 | Local backup core (Client.Backup); 2681 tests, 0 warnings; real exe start-up |
| 2026-10-10 | MISS-04b | 7a6f5fa | Restore across a restart (IStartupPreparation, before-restore copy); 2699 tests, 0 warnings; real exe restore at start |
| 2026-10-10 | MISS-04c | 4bd4772 | Daily scheduled backup, catch-up, retry pause, shell notice; 2725 tests, 0 warnings; real exe notice after a failed scheduled backup |
| 2026-10-10 | MISS-04d | 449c94e | Backup screen with restart after a confirmed restore; 2739 tests, 0 warnings; real exe: settings, backup, check, restore, restart, Arabic |
| 2026-10-10 | MISS-04e1 | d01ad63 | Encrypted cloud backup format library (recovery code, .gpbak, escrow slot); 2753 tests, 0 warnings |
| 2026-10-10 | MISS-04e2 | 05c6b1c | Decision 8 (real module, HTTP outside); CloudBackup module + Client.CloudBackup.Http; 2779 tests, 0 warnings; real exe start-up with the module |
| 2026-10-11 | MISS-04e3 | 72ad7be | Cloud backup screen and restore from the cloud; 2791 tests, 0 warnings; real exe end to end against the real vendor servers |
| 2026-10-12 | MISS-04f | 22d3c4e | Decisions 9-11; vendor escrow recovery (request, AdminPortal approval, offline tool, restore key bound to the PC, new code asked for); MISS-04 complete; 2814 tests, 0 warnings; real exe end to end: PC A backs up, PC B recovers through the vendor |
| 2026-10-14 | MISS-05 | b178622 | Decisions recorded; log file next to the database (masked), crash reports, Administration > Support with the support file; 2845 tests, 0 warnings; real exe: failed start reported, notice, Support screen, support file saved |
| 2026-10-14 | MISS-06 | 732dcb4 | Decisions recorded; soak test (2,100 sales reconciled, p95 89 ms after the drawer fix) and UI-automated workflow on the real executable; defects fixed: drawer shift read in full per cash sale, receipts in UTC; 2853 tests + 2 opt-in, 0 warnings |
| 2026-10-14 | MISS-07a | 8c416b5 | Decisions recorded; printers installed in Windows (RAW print queue, queue state in plain words); 2875 tests + 3 opt-in, 0 warnings |
| 2026-10-14 | MISS-07b | 8758d21 | Devices screen (POS-owned, device-neutral platform setup, installation-local settings); 2893 tests + 3 opt-in, 0 warnings; real exe: Windows list, network refusal, scanner test, save + restart |
| 2026-10-14 | MISS-07c | a5c81d8 | Receipts printed again from the till (last sale + today's and yesterday's), a copy with the recorded payments, audited; 2900 tests + 3 opt-in, 0 warnings; real exe: end-to-end test decodes both copies |
| 2026-10-14 | MISS-07d | ee7e849 | Device check for the user (MISS-07_DEVICE_CHECK.md); receipt pictures follow the paper width (58 mm fix); 2901 tests + 3 opt-in, 0 warnings; real exe: paper choices and saved widths. MISS-07 open until the check is run on real devices |
| 2026-10-14 | PKG-01a | c60711a | The launcher GenericPOS.exe (assembled folder, module file ownership, hold-back of updates that never start); 2923 tests + 3 opt-in, 0 warnings; real exe: installed and assembled starts |
| 2026-10-14 | PKG-01b | 535dc08 | Updates used at run time: restart through the launcher, "Restart now", Administration > Updates; 2944 tests + 3 opt-in, 0 warnings; real exe: POS 1.0.1 installed from a file, confirmed, rolled back. PKG-01 complete |
| 2026-10-15 | MISS-08 | 0237a3c | Added at the user's request: UI redesign before packaging (decisions to be settled with the user first) |
| 2026-10-15 | MISS-08, MISS-09 | ba835ef | MISS-08 direction A chosen (clean white with a side menu); MISS-09 added at the user's request: product name, brand and logo |
| 2026-10-15 | MISS-08 | e06228b | Decisions: blue accent, touch-sized till, dark theme within MISS-08 (per user, following Windows by default) |
| 2026-10-15 | MISS-08, MISS-09 | 80ad068 | MISS-08 paused; MISS-09 started first (brand brief: bilingual, any small business, premium) and widened to brand colours and a brand sheet |
| 2026-10-15 | MISS-09 | 419ff0b | Name chosen: Matjar / متجر |
| 2026-10-15 | MISS-09 | 8bc51c1 | Logo concept chosen: mix A (framed م with a gold dot, name in both scripts) |
| 2026-10-15 | MISS-09 | 61329c7, dec59d1 | Palette 2 (Emerald and sand) chosen; final logo SVGs, the icon (.ico 16-256) and the brand sheet `branding/BRAND.md`; applying the brand in the application goes with MISS-08 |
| 2026-10-15 | MISS-08a, MISS-09 | 5b5beb3 | The Matjar theme (light + dark colour sets, shared control styles), all 25 views on theme names, the shell and sign-in redesigned with the logo, the Matjar icon; 2946 tests + 3 opt-in, 0 warnings; real exe: first run and nine screens shot; the end-to-end test passes |
| 2026-10-15 | MISS-08b | adad110 | The till for touch, rounded drop-down lists, text-box hints; 2946 tests + 3 opt-in, 0 warnings; real exe: end-to-end sale on the new till |
| 2026-10-15 | MISS-08 (demo) | c67d24f | Demo shop builder for trying the application by hand (owner's request): tests/EndToEnd.Tests/DemoShopBuilder.cs, GENERICPOS_DEMO=1 - a shop entered through the real screens in %LOCALAPPDATA%\MatjarDemo with a start file |
| 2026-10-15 | MISS-08 (owner's review) | 7ede0c8 | Fixes from the owner's first try: the window frame was mirrored in Arabic (title bar, close buttons, position) and the mouse did not work there - the direction now goes on the content only (Shell/WindowDirection); a replacing window opens where the old one was, and a window too large for the screen opens maximised; date fields in the theme (rounded frame, calendar icon); a line between menu groups and the group titles in the accent colour; the screen title named ScreenTitleText. 2946 tests + 3 opt-in, 0 warnings; the end-to-end test passes |
| 2026-10-15 | MISS-08 (owner's review 2) | 64b80ac | Text boxes could not be clicked (owner): the rounded text-box template kept the typing area to one centred line, so on tall boxes a click on the frame never reached it - the typing area now fills the box (text, password and date fields); HitTestTests (+2) hit-test every enabled control of every screen in both directions, bound to its real view model, in an off-screen window - 30 failures on the old template, none now. 2948 tests + 3 opt-in, 0 warnings |
| 2026-10-17 | MISS-08 (owner's review 3) | 90be754 | Still nothing in the open screen took a click - text boxes, drop-down lists, buttons - while the side menu worked (owner, both languages). Cause in the shell, not the screens: the "locked screen" text shared the screen's cell, lay on top of it and was always shown; an empty TextBlock still takes the mouse over its whole rectangle. It is now shown only for a locked screen (ShellViewModel.IsLocked) and never takes the mouse. ShellHitTestTests (+3) hit-test a screen inside the real MainWindow in both directions and a locked screen (the screen-only HitTestTests could not see the shell): failed on the old shell, pass now. 2951 tests + 2 opt-in skipped, 0 warnings; real exe: a click in the screen area opens a drop-down list (posted clicks cannot press WPF buttons or focus boxes even in the working side menu, so the owner confirms those by hand) |
| 2026-10-17 | MISS-08c | 5b0938e | Owner's choices from drawn options (actions on each row, the editor beside the list, settings in two columns of white boxes) and the approved pilot: the main action by the shell's title (ScreenParts.HeaderActions), theme pieces (Button.Link, Button.RowMenu, Box, Panel.Side), plain tables; Products and Backup; 2951 tests |
| 2026-10-17 | MISS-08c | 433eafd | Customers, Suppliers, Warehouses, Tax rates, Prices, Stock, Categories and units, Cloud backup, Devices, License, Updates, Support on the patterns; row commands replace the selection commands; the end-to-end test and the demo builder follow |
| 2026-10-17 | MISS-08c | 96254f2 | Purchase orders, Users, Roles (the form where the chosen record shows), Sales history, Audit log, Cash drawer, Business overview in white boxes; the till: cashier and Close till by the title, the payment fits above Checkout on a 720 px window, the discount kind readable; Arabic: dates, times and signed amounts kept in order (left-to-right marks, ARCH-UI-003), the installation ID readable; all 22 screens and the panels shot in English and Arabic; 2953 tests + 2 opt-in, 0 warnings; the end-to-end test passes |
| 2026-10-17 | MISS-08d | 64f6aac | The dark theme per user (owner's choices: a sun / moon button with Like Windows / Light / Dark; sign-in follows Windows; a Windows change applies at the next sign-in): User.Theme + SetUserTheme / GetUserTheme + migration AddUserTheme; Windows' app mode read; applied at sign-in and at once from the menu; dark title bars (DWM); every screen shot dark in English and Arabic; 2965 tests + 2 opt-in, 0 warnings; the end-to-end test passes. MISS-08 complete |
| 2026-10-19 | MISS-10..MISS-18, LATER-09, LATER-10 | 197592a | Added after a review of the whole product (web search) and the user's requests: returns and refunds, e-receipts for the tax authority (countries to decide), selling on credit, accounting-lite, the till redesigned with search suggestions (debounced), frequent sellers and low-stock warnings (toast + a Running low section in Stock), labels, product import, end-of-day report, drawing up the packages; loyalty/promotions and scale barcodes for later |
| 2026-10-19 | MISS-11 | d5dd92a | Owner's decision: sold in both Egypt and Saudi Arabia. Plan `MISS-11_E_RECEIPTS_PLAN.md` from the ETA SDK and ZATCA's documents: a Fiscal module with an Egypt and a Saudi part, the fiscal document in the sale's transaction, an outbox within 24 hours, QR printed offline; steps 11a-11f; open questions for the owner |
| 2026-10-19 | MISS-11, LATER-11 | 8a98d23 | Owner's decisions on the plan: Egypt first then Saudi Arabia, shop sales only (B2B later, LATER-11), test accounts before the release check, MISS-10 before MISS-11, a tax adviser's review in each country |
| 2026-10-19 | MISS-10 | 3c0eeaa | Owner's decisions on returns and refunds (from a drawn flow): till + Sales history, only against a recorded sale, the cashier chooses cash or card, store credit later (MISS-12), 14-day limit as a setting with a late-returns permission, back to stock or damaged per line, anyone who can sell may refund, reason required, return receipt always printed; steps 10a-10c |
| 2026-10-19 | MISS-10a | a51717a | The return itself: Sales records returns against completed sales (never more than sold minus earlier returns; each line's refund is its share of what was paid, the last units take the rest; back to stock or damaged per line; migration AddReturnStockAndRefund); Payments records refunds (Direction, migration AddPaymentDirection); POS RefundSaleCommand in one transaction (stock back into the warehouse it was sold from, the refund, cash out of the drawer only if it holds enough), audited; PosReturns:DaysAllowed (14) and the late-returns permission pos.return.late; receipt-number lookup. 2971 tests + 2 opt-in, 0 warnings |
| 2026-10-19 | MISS-10b | 5c5cf6f | The return screens (owner's choices from drawn options: return mode in the till, touch steppers with a Shelf / Damaged switch, the receipt number plus "Return" in Recent sales): the till's "Return..." (receipt number typed or scanned - the box takes the focus), the sale's lines with − / + (never below 0 nor above what is left) and Shelf / Damaged, the refund as Sales will compute it, the method chosen by the cashier, a required reason, "Give refund"; the sale in progress is kept and scans do not reach it meanwhile; a late sale says who can refund it. Sales history's "⋯ > Return..." asks the shell for the screen that handles "sale.return" (new neutral request: ScreenRequest, ScreenDescriptor.Handles, IScreenRequestHandler, IShellNavigation.OpenForAsync), so Sales does not know POS. POS.Contracts: IPOSService.RefundSaleAsync, IPOSReader.GetReturnableSaleAsync / FindReturnableSaleAsync. Shared Segments / Segment switch style. Checked on the real application in English and Arabic. 2989 tests + 2 opt-in, 0 warnings |
| 2026-10-19 | MISS-10c | c86b405 | The return receipt and returns in the figures (owner's choices from drawn options: the full return receipt, a Refunded column with the net in Sales history, Refunds and Net takings in the Business overview): the RETURN receipt is always printed (its own number R-..., the receipt it returns, damaged lines marked, REFUND TOTAL, how it was given, the reason, a customer signature line) and the drawer opens for a cash refund; a device problem is told and the refund stands. Sales history: Refunded per sale, "refunds ... net ..." in the summary, Returned per line. Business overview: Refunds and Net takings in the Sales card and per day - a refund counts on the day it was given (ISalesReader.GetRefundsBetweenAsync). The Cash drawer already showed "Cash refund" movements. MISS-10 complete. 2993 tests + 2 opt-in, 0 warnings |
| 2026-10-20 | MISS-11a-1 | 8551db8 | Owner's decisions for 11a (keep selling and queue, the Fiscal screen as boxes + list, warnings for managers and a short line on the till, the country locked after the first document; MISS-11_E_RECEIPTS_PLAN.md section 5). A new Fiscal module (Domain/Application/Contracts/Infrastructure/UI, licensed module "fiscal", capability fiscal.manage, tables fis_Settings / fis_Tills, migration InitialFiscalSchema): the country (off / Egypt / Saudi Arabia) and the shop's tax details checked in each authority's form, this till's record (one installation is one till; its counter and last hash for the chain), IFiscalCountryPart (without the country's part nothing is issued), IFiscalSetupReader; the Electronic receipts screen (Administration). Wired into the desktop, the hosts and the architecture rules (ARCH-FIS-001..016). 3035 tests + 2 opt-in, 0 warnings; checked on the real application in English and Arabic |
| 2026-10-20 | MISS-11a-2 | 9d483a9 | The fiscal document of every sale and return, made in the SAME transaction (fis_Documents, migration AddFiscalDocuments): Fiscal.Contracts IFiscalRecorder, called by POS checkout and refund (optional module); the country part builds it at the next place of this till's chain (number, previous hash, hash, payload, QR); a document that cannot be saved means no sale; one the part cannot build is kept as NotBuilt with its reason, outside the chain, and the cashier is told (the sale stands - keep selling); one document per sale / return. ARCH-POS-021. 3045 tests + 2 opt-in, 0 warnings; the demo (Egypt chosen, no country part yet) sells as before |
| 2026-10-20 | MISS-11a-3 | 2c54d35 | The outbox and the warnings: a background sender (Fiscal:Sender, every 60 s) hands what waits to the country part in chain order and checks what was handed over (IFiscalCountryPart.SendAsync / CheckAsync); not handed over = tried again after 1, 2, 4 ... up to 30 minutes; "Send now" by the Fiscal screen's title (fiscal.manage, audited); states Waiting / Sent / Accepted / Rejected (the authority's reasons) / NotBuilt (migration AddFiscalSending). The documents list with a filter on the Fiscal screen. Warnings (owner's decision): the status bar for those who manage e-receipts (could not be made, refused, waiting over 6 hours) through a new module-neutral IShellNoticeProvider; a line on the till when documents have waited over 12 hours (IPOSReader.GetFiscalNoticeAsync over Fiscal.Contracts IFiscalNotices). MISS-11a complete. 3054 tests + 2 opt-in, 0 warnings; checked on the real application in English and Arabic with sample documents (removed afterwards) |
| 2026-10-20 | MISS-11b | (this commit) | The tax authority's codes (owner's decisions: all on the Electronic receipts screen; a valid GS1 barcode is the code; EGS codes suggested from the SKU and exported for the ETA portal; missing codes in the status bar; plan section 6): fis_ProductCodes / fis_UnitCodes / fis_TaxCodes (migration AddFiscalCodes); GS1 check digit and EGS form checks; FiscalCodeBook resolves each line's codes for the country part (FiscalBuildInput.LineCodes); new read-only contracts Catalog ICatalogListing and Pricing ITaxRateListing; the Codes box (products / units / tax rates, Egypt and Saudi columns), Suggest EGS codes, Export for the ETA portal, Save codes. 3070 tests + 2 opt-in, 0 warnings; checked on the real application in English and Arabic |
| 2026-10-21 | MISS-11c | (this commit) | Owner's decisions for Egypt's e-receipt (plan section 7, two of them from drawn options): the general Receipt type (s / r), a split payment sends its largest payment's code, the buyer's name and national ID asked at the till at or above 150,000 EGP, documents unsent after 24 hours held as Late with "Send late receipts" after the portal's approval, "Correct and resend" for rejections, an own QR encoder (QRCoder only in tests), the till's registration as a summary box + a window (secrets with DPAPI), the QR large and centred; the ETA SDK facts checked and what is still to confirm; steps 11c-1..11c-4 |
| 2026-10-21 | MISS-11c-1 | (this commit) | Egypt's receipt itself (owner's choice from drawn options for the buyer: in the payment area, only when needed): a new country part Fiscal.Egypt builds the ETA receipt v1.2 of each sale (s) and return (r, referenceUUID) - the JSON and the ETA's serialized form from one tree, the UUID chain (SHA-256, the previous receipt's UUID inside), amounts worked back net of tax so every total is what was charged, the payment code of the largest payment, the QR text; the seller's branch address in the ETA's fields (migration AddFiscalAddressAndSerial, the old line kept as the street) and the till's serial number on the Electronic receipts screen; the buyer's name and national ID asked at the till at or above 150,000 EGP and required by checkout; sending waits for the till's registration (11c-3); ARCH-FIS-017/018; 3097 tests |
| 2026-10-21 | MISS-11c-2 | (this commit) | The QR on the receipt (owner's decisions: Matjar's own encoder, QRCoder only in the tests; drawn option A - large and centred under the totals with the title and the short UUID): Platform.Core QrCode (byte mode, level M, versions 1-40, the penalty-chosen mask) equal module for module to QRCoder; the receipt's mark (Fiscal.Contracts FiscalReceiptMark with each document, IFiscalReceiptMarks for copies; Egypt: the Arabic title and UUID) printed after the payments on the sale receipt, its copy and the return receipt - whole-dot modules about 30 mm, a GS v 0 picture on a text receipt, drawn in place on an Arabic one; 3118 tests |
| 2026-10-21 | MISS-11c-3 | (this commit) | The till's registration and sending (owner's decisions: no issuer signature for now, every 5 minutes, the environment locked after the first send; drawn option B - a summary box and a window): the registration on the till (migration AddFiscalTillRegistration) with the client secret and pre-shared key protected by Windows outside the database; the ETA sign-in for a token, batches of up to 500 receipts, each receipt handed over or refused in the ETA's words, submissions read back page by page; Fiscal.Contracts IFiscalHttpTransport and a new Client.Fiscal.Http transport (the module never reaches the network); "Register this till..." and "Test sign-in"; ARCH-FIS-019; 3138 tests |
| 2026-10-21 | MISS-11c-4 | (this commit) | Late documents and corrections (owner's decisions: held as Late after 24 hours, "Send late receipts" after the portal's approval with a fresh sign-in, "Correct and resend" for refusals and "Build and send" for documents that could not be made; drawn option A - the late line with its button and a row's "..." menu): each document keeps what it was made from (migration AddFiscalLateAndCorrections); a corrected copy at the same place of the chain naming the refused one (Egypt: referenceOldUUID), the refused one kept as Replaced; late ones in the status bar, the screen and the till's line. MISS-11c complete (the pre-production run is part of 11f); 3146 tests |
| 2026-10-22 | MISS-11d | (this commit) | Owner's decisions for Saudi Arabia's e-invoice (plan section 8, two of them from drawn options): before onboarding a short QR (tags 1-5) and the invoice signed later; the signing key non-exportable in the Windows key store; onboarding with one button and its steps ticked; "Correct and resend" as a corrected copy at the end of the chain; the title and VAT number on top and the QR under the totals; the certificate's expiry warned 30 days before (the till's line at 7); reported right after each sale; ZATCA's SDK for the tests. Facts checked against ZATCA's security standard v1.2; steps 11d-1..11d-4 |
| 2026-10-22 | MISS-11d-1 | (this commit) | Saudi Arabia's invoice (owner's choices: the seller's identification with its type and the national address - drawn option A; credit notes for returns now; ZATCA's SDK downloaded by the owner): new country part Fiscal.Saudi - the simplified tax invoice (388) and credit note (381, the sale's number and the return's reason) in UBL 2.1, ICV and PIH, the hash (own canonical XML checked against .NET's), amounts net of VAT with the halala as rounding, the QR's first five fields before onboarding, no Late hold; the Saudi fields on the screen (migration AddFiscalSaudiSeller); 3177 tests |
| 2026-10-22 | MISS-11d-2 | (this commit) | ZATCA's stamp and the Saudi receipt (owner's choices: labels in Arabic and English - drawn option A; nothing under the QR; the key for this Windows user; committed without the SDK check, its details to confirm in 11f): the enveloped XAdES signature as ZATCA's SDK is known to make it, the QR's nine tags, the invoice's hash unchanged so earlier invoices are stamped later; the key in the Windows key store (secp256k1, not exportable); the title and VAT number on top, the invoice's totals with a rounding line; 3190 tests |
| 2026-10-22 | MISS-11d-3 | (this commit) | Onboarding the till with ZATCA (owner's choices: tested against ZATCA's public developer sandbox; simulation and production in the window; the till box with "Onboard this till..." / "Renew..." - drawn option A; the earlier invoices signed at its end): the CSR, the compliance CSID, three compliance checks, the production CSID and renewal; the certificate on the till, its secret protected, the key in the Windows key store; the expiry warned 30 days before and on the till in the last 7. Checked against ZATCA's sandbox: onboarding, renewal and Matjar's invoices pass without warnings (QR tag 4 fixed to the amount due) - the 11d-1/11d-2 details confirmed; 3199 tests + 4 opt-in |
| 2026-10-28 | MISS-11d-4 | (this commit) | Reporting to ZATCA (owner's decisions: right after each sale; the opt-in tests may report to the sandbox; accepted with warnings shown; corrections at the end of the chain): each signed invoice reported singly with the till's certificate, REPORTED / NOT_REPORTED / refused sign-in / busy handled; the outbox woken a moment after a sale; "Correct and resend" as a new invoice at the end of the chain. Two fixes found by reporting to ZATCA's sandbox: the certificate digest of its Base64 text, and the signed properties in ZATCA's layout with self-closed empty elements. Checked on the real app against a stand-in ZATCA on this computer. MISS-11d complete (the simulation run is part of 11f); 3206 tests + 6 opt-in |
| 2026-10-28 | MISS-11e | (this commit) | Owner's decisions for returns without an e-receipt (plan section 9): in Egypt, ETA's Return Receipt Without Reference (RWR, reason B, the sale's time) for a return of a sale made before e-receipts were on - a sale whose e-receipt could not be made is made first; the buyer asked at the till when such a return reaches 150,000 EGP; returns still start from a Matjar receipt; past ETA's 540 days the till warns and the return gets no e-receipt. Saudi Arabia already issues a credit note for every return (11d-1). Facts checked against ETA's SDK |
| 2026-10-28 | MISS-11e | (this commit) | Returns without an e-receipt (plan section 9): Egypt's Return Receipt Without Reference (RWR, reason B, the sale's receipt number and time, no referenceUUID) for a return of a sale made before e-receipts were on; a sale whose receipt is not made yet is made first; the buyer of such a return asked at the till at or above 150,000 EGP (the till's return mode shows the buyer's boxes; refused without them); past ETA's 540 days the return is not built and the till warns. Saudi Arabia unchanged (credit notes since 11d-1). The refund panel's fields scroll. Checked on the real app (the Egypt demo; nothing sent). MISS-11e complete; 3216 tests + 6 opt-in |
| 2026-12-07 | MISS-12 | (this commit) | Owner's decisions for selling on credit: a limit per customer set by a manager (over it only with an audited permission); payments collected at the till and on the Customers screen; a return of a credit sale lowers what is owed first; money may stay on the account and be spent at the till (MISS-10's store credit); days to pay (default 30) with an overdue list and a till warning; statements on the receipt printer and A4 / PDF; opening balances; the credit receipt with the balance and a signature line. A module of its own; steps 12a-12d |
