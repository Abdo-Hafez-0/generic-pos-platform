namespace CashManagement.Contracts
{
    /// <summary>The cash permissions other modules ask for.</summary>
    public static class CashCapabilities
    {
        /// <summary>MISS-17: whoever holds it may see how much cash the open drawer should hold; nobody else is told, not even in a refusal.</summary>
        public const string ViewExpected = "cash.expected.view";
    }
}

namespace CashManagement.Contracts.Models
{
    public enum CashMovementKindContract
    {
        PayIn = 1,
        PayOut = 2,
        CashSale = 3,
        CashRefund = 4,
        AccountPayment = 5,   // MISS-12b: cash a customer paid towards their account
        AccountPayout = 6     // MISS-12c: money in a customer's favour given back in cash
    }

    /// <summary>Read model of a cash drawer session. Never exposes CashManagement.Domain types.</summary>
    public sealed record CashSessionResult(
        Guid SessionId,
        string DrawerCode,
        string OpenedBy,
        decimal OpeningFloat,
        decimal Balance,
        bool IsOpen,
        DateTime OpenedAt);

    /// <summary>MISS-17: one movement of a shift. <paramref name="Amount"/> is always positive; the kind says in or out.</summary>
    public sealed record CashShiftMovementResult(CashMovementKindContract Kind, decimal Amount, string? Reason, string? RecordedBy, DateTime RecordedAtUtc);

    /// <summary>
    /// MISS-17: a whole shift, open or closed, with every movement. <paramref name="PreviousClosedAtUtc"/>: when the same drawer's shift before
    /// this one was closed (null: this is its first).
    /// </summary>
    public sealed record CashShiftResult(
        Guid SessionId, string DrawerCode, string OpenedBy, DateTime OpenedAtUtc, decimal OpeningFloat, decimal Expected,
        DateTime? ClosedAtUtc, string? ClosedBy, decimal? Counted, decimal? Variance, string? Notes,
        IReadOnlyList<CashShiftMovementResult> Movements, DateTime? PreviousClosedAtUtc);

    /// <summary>
    /// MISS-17: money by one way of paying. <paramref name="Method"/> is the payment method's name ("Cash", "Card", "Other", "Account");
    /// <paramref name="Detail"/> says which other way (for example a bank transfer).
    /// </summary>
    public sealed record ShiftMethodTotal(string Method, string? Detail, decimal Received, decimal GivenBack)
    {
        public decimal Net => Received - GivenBack;
    }

    /// <summary>MISS-17: what one cashier sold (null: sales not made at the till).</summary>
    public sealed record ShiftCashierTotal(string? Cashier, int SaleCount, decimal Total);

    /// <summary>MISS-17: a product sold in the shift.</summary>
    public sealed record ShiftProductTotal(Guid ProductId, string Name, decimal Quantity, decimal Total);

    /// <summary>MISS-17: a pay-in or pay-out made by hand (an expense or a supplier paid in cash is one too).</summary>
    public sealed record ShiftPayInOut(bool IsPayIn, decimal Amount, string? Reason, string? RecordedBy, DateTime RecordedAtUtc);

    /// <summary>MISS-17: the drawer's cash. <see cref="Counted"/> and <see cref="Difference"/> are null while the shift is open.</summary>
    public sealed record ShiftCash(
        decimal OpeningFloat, decimal Sales, decimal Refunds, decimal AccountPayments, decimal AccountPayouts, decimal PayIns, decimal PayOuts,
        decimal Expected, decimal? Counted, decimal? Difference);

    /// <summary>MISS-17: sales and refunds made between the previous shift and this one, with no shift open (cash needs one, a card does not).</summary>
    public sealed record ShiftOutside(int SaleCount, decimal Sales, int RefundCount, decimal Refunds)
    {
        public bool IsEmpty => SaleCount == 0 && RefundCount == 0;
    }

    /// <summary>
    /// MISS-17: the figures of a shift - the end-of-day report once it is closed, the "report so far" while it is open. Sales are the ones
    /// completed and refunds the ones given during the shift, tax included. <see cref="HasSales"/> false: not this till's drawer, so only its cash.
    /// </summary>
    public sealed record ShiftReportResult(
        Guid SessionId, string DrawerCode, string OpenedBy, DateTime OpenedAtUtc, DateTime? ClosedAtUtc, string? ClosedBy, string? Notes, DateTime AsOfUtc,
        bool HasSales,
        int SaleCount, decimal SalesBeforeDiscounts, decimal Discounts, decimal Sales, decimal SalesTax,
        int RefundCount, decimal Refunds, decimal RefundsTax,
        IReadOnlyList<ShiftMethodTotal> Methods, IReadOnlyList<ShiftMethodTotal> AccountMoney,
        IReadOnlyList<ShiftCashierTotal> Cashiers, IReadOnlyList<ShiftProductTotal> TopProducts,
        IReadOnlyList<ShiftPayInOut> PayInsAndOuts, ShiftCash Cash, ShiftOutside Outside)
    {
        public bool IsClosed => ClosedAtUtc is not null;
        public decimal NetSales => Sales - Refunds;
        public decimal NetTax => SalesTax - RefundsTax;
    }

    /// <summary>MISS-17b: one line of the report as it is shown and printed: <see cref="Right"/> (an amount) ends it; <see cref="Rule"/> is a separator.</summary>
    public sealed record ShiftReportLine(string Left, string Right = "", bool Bold = false, bool Rule = false);

    /// <summary>MISS-17b: the report written out in the language the app is showing - the same lines on screen and on paper.</summary>
    public sealed record ShiftReportPage(string Title, IReadOnlyList<ShiftReportLine> Lines);

    /// <summary>The report, or why it cannot be read. <paramref name="CanPrint"/>: a receipt printer is set up on this computer.</summary>
    public sealed record ShiftReportOutcome(ShiftReportResult? Report, string? ErrorCode, string? ErrorMessage, ShiftReportPage? Page = null, bool CanPrint = false)
    {
        public bool IsSuccess => Report is not null;
    }

    public sealed record ShiftReportPrintOutcome(bool IsSuccess, string? ErrorCode, string? ErrorMessage);

    /// <summary>
    /// A request to record cash going in or out of an open session. Reason is required for PayIn/PayOut. A reference (type + ID, e.g. "sale" + sale ID)
    /// makes the call idempotent per kind: the same reference is rejected with CashManagement.Movement.DuplicateReference.
    /// </summary>
    public sealed record RecordCashMovementRequest(
        Guid SessionId,
        CashMovementKindContract Kind,
        decimal Amount,
        string? Reason = null,
        string? ReferenceType = null,
        Guid? ReferenceId = null,
        string? RecordedBy = null);

    public sealed record RecordCashMovementResult(bool IsSuccess, Guid MovementId, decimal BalanceAfter, string? ErrorCode, string? ErrorMessage)
    {
        public static RecordCashMovementResult Success(Guid movementId, decimal balanceAfter) => new(true, movementId, balanceAfter, null, null);

        public static RecordCashMovementResult Failure(string errorCode, string errorMessage) => new(false, Guid.Empty, 0m, errorCode, errorMessage);
    }
}

namespace CashManagement.Contracts.Interfaces
{
    using CashManagement.Contracts.Models;

    /// <summary>
    /// Lets other modules (a future POS/Payments integration) record cash in the drawer without knowing how sessions are stored.
    /// Implemented by CashManagement.Infrastructure.Services.CashMovementRecorder. Fully offline.
    /// </summary>
    public interface ICashMovementRecorder
    {
        Task<RecordCashMovementResult> RecordMovementAsync(RecordCashMovementRequest request, CancellationToken cancellationToken = default);
    }

    /// <summary>Read-only access to cash sessions. Implemented by CashManagement.Infrastructure.Services.CashSessionReader.</summary>
    public interface ICashSessionReader
    {
        /// <summary>The open session of a drawer (case-insensitive), or null.</summary>
        Task<CashSessionResult?> GetOpenSessionAsync(string drawerCode, CancellationToken cancellationToken = default);

        Task<CashSessionResult?> GetSessionAsync(Guid sessionId, CancellationToken cancellationToken = default);

        /// <summary>MISS-17: a shift with every movement, for its report; null when there is none.</summary>
        Task<CashShiftResult?> GetShiftAsync(Guid sessionId, CancellationToken cancellationToken = default) => Task.FromResult<CashShiftResult?>(null);
    }

    /// <summary>
    /// MISS-17: the report of a shift for the Cash drawer screen. Implemented by the till (POS), which knows the sales and the payments, so this
    /// module depends on none of them. Closed shifts: whoever may open and close shifts; an open one: only who may see the expected cash.
    /// </summary>
    public interface IShiftReports
    {
        Task<ShiftReportOutcome> GetAsync(Guid sessionId, CancellationToken cancellationToken = default);

        /// <summary>MISS-17b: prints it on this computer's receipt printer; whoever may read it may print it.</summary>
        Task<ShiftReportPrintOutcome> PrintAsync(Guid sessionId, CancellationToken cancellationToken = default);
    }
}
