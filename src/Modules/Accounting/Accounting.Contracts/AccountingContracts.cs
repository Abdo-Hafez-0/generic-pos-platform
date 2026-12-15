namespace Accounting.Contracts.Models
{
    /// <summary>How an expense or a supplier payment was paid. Mirrors Accounting.Domain's AccountingPaymentMethod.</summary>
    public enum AccountingPaymentMethodContract
    {
        Cash = 1,
        BankTransfer = 2,
        Other = 3
    }

    /// <summary>
    /// Cash to take out of (or put back into) this computer's drawer shift for the accounting module (MISS-13b): <see cref="ReferenceType"/> and
    /// <see cref="ReferenceId"/> name what it is for (e.g. "expense" + the expense's ID; the same reference is taken once), <see cref="Reason"/> is
    /// the movement's reason on the Cash drawer screen.
    /// </summary>
    public sealed record AccountingCashRequest(string ReferenceType, Guid ReferenceId, decimal Amount, string Reason);

    /// <summary>Whether the cash moved, the drawer it moved in, or why not (a plain sentence).</summary>
    public sealed record AccountingCashResult(bool IsSuccess, string? DrawerCode, string? ErrorCode, string? ErrorMessage)
    {
        public static AccountingCashResult Success(string drawerCode) => new(true, drawerCode, null, null);
        public static AccountingCashResult Failure(string code, string message) => new(false, null, code, message);
    }

    /// <summary>
    /// MISS-13c: goods received from (or sent back to) a supplier, from Purchasing's operation: <see cref="ReferenceType"/> and
    /// <see cref="ReferenceId"/> name the delivery or the return (each is recorded once), <see cref="Amount"/> is their value at the order's
    /// unit costs, <see cref="Document"/> the order's or return's number.
    /// </summary>
    public sealed record SupplierGoodsRequest(Guid SupplierId, string ReferenceType, Guid ReferenceId, decimal Amount, string? Document, string? RecordedBy = null);

    /// <summary>Whether the supplier's account took the entry, and what the shop owes the supplier after it.</summary>
    public sealed record SupplierLedgerOutcome(bool IsSuccess, decimal BalanceAfter, string? ErrorCode, string? ErrorMessage)
    {
        public static SupplierLedgerOutcome Success(decimal balanceAfter) => new(true, balanceAfter, null, null);
        public static SupplierLedgerOutcome Failure(string code, string message) => new(false, 0m, code, message);
    }

    /// <summary>
    /// MISS-13d: the profit of a period (owner, 2026-12-12): sales without tax less refunds without tax = net sales; less the cost of what was
    /// sold (returns to stock give theirs back) = gross profit; less the expenses = net profit. <see cref="LinesWithoutCost"/> counts sale lines
    /// whose product has no cost (the profit is then too high); <see cref="CostFromTodaysPrice"/> is the part of the cost taken from today's cost
    /// (sales made before costs were recorded on each sale).
    /// </summary>
    public sealed record ProfitSummary(decimal NetSales, decimal CostOfSales, decimal Expenses, int LinesWithoutCost, decimal CostFromTodaysPrice)
    {
        public decimal GrossProfit => NetSales - CostOfSales;
        public decimal NetProfit => GrossProfit - Expenses;
    }

    /// <summary>One expense that counts (cancelled ones are left out): the shop's day it is for, its category and amount.</summary>
    public sealed record ExpenseEntry(Guid ExpenseId, DateOnly SpentOn, Guid CategoryId, string CategoryName, decimal Amount,
        AccountingPaymentMethodContract Method, string? Note);
}

namespace Accounting.Contracts.Interfaces
{
    using Accounting.Contracts.Models;

    /// <summary>
    /// MISS-13b (owner, 2026-12-12: cash for expenses and supplier payments goes through the till's cash desk, as in MISS-12c): the cash desk
    /// of this computer's drawer - implemented by the TILL module (POS), which knows its drawer, so this module never depends on the till.
    /// <see cref="TakeCashAsync"/> and <see cref="ReturnCashAsync"/> run INSIDE the caller's operation (one transaction): a failure leaves the
    /// caller to roll everything back. The caller has already authorized the user.
    /// </summary>
    public interface IAccountingCashDesk
    {
        /// <summary>Cash can be used here: the drawer is kept on this computer (the cash module is installed).</summary>
        Task<bool> CanUseCashAsync(CancellationToken cancellationToken = default);

        /// <summary>Takes the cash out of the open shift (a Pay out with the reason); refused when no shift is open or it holds less.</summary>
        Task<AccountingCashResult> TakeCashAsync(AccountingCashRequest request, CancellationToken cancellationToken = default);

        /// <summary>Puts cash taken earlier back into the open shift (a Pay in with the reason) - e.g. an expense cancelled.</summary>
        Task<AccountingCashResult> ReturnCashAsync(AccountingCashRequest request, CancellationToken cancellationToken = default);

        /// <summary>Opens the drawer after the operation committed (when the till does so for cash); a sentence when the device failed, else null.</summary>
        Task<string?> OpenDrawerAsync(CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// MISS-13c (owner, 2026-12-12: Purchasing stays the record of goods and tells this module what was received and returned): the
    /// suppliers' accounts, changed from Purchasing's operation - inside its transaction, for a user it already authorized. A supplier without
    /// an account gets one. Implemented by Accounting.Infrastructure.Services.SupplierLedger.
    /// </summary>
    public interface ISupplierLedger
    {
        Task<SupplierLedgerOutcome> RecordGoodsReceivedAsync(SupplierGoodsRequest request, CancellationToken cancellationToken = default);

        Task<SupplierLedgerOutcome> RecordGoodsReturnedAsync(SupplierGoodsRequest request, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// MISS-13d: the profit for other modules (the Business overview's Profit card). No permission check: the caller checks that the user may
    /// see costs. Null when the sales module is not installed (there is no profit to show).
    /// </summary>
    public interface IProfitReader
    {
        /// <summary>The shop's days from <paramref name="from"/> to <paramref name="to"/> (both included, on the computer's clock).</summary>
        Task<ProfitSummary?> GetProfitAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    }

    /// <summary>The shop's expenses for other modules (MISS-13d's profit): read-only, no permission check (the caller checks its own).</summary>
    public interface IExpenseReader
    {
        /// <summary>The expenses that count for the days from <paramref name="from"/> to <paramref name="to"/> (both included), by day.</summary>
        Task<IReadOnlyList<ExpenseEntry>> GetExpensesAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    }
}
