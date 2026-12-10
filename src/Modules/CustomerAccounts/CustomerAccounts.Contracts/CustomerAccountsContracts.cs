namespace CustomerAccounts.Contracts.Models
{
    /// <summary>What an entry on a customer's account is (mirrors the module's own kinds; never exposes CustomerAccounts.Domain types).</summary>
    public enum AccountEntryKindContract
    {
        Opening = 1,
        Sale = 2,
        Payment = 3,
        Return = 4,
        PaidOut = 5
    }

    /// <summary>
    /// A customer's account as other modules see it (MISS-12). <see cref="Balance"/> is what the customer owes (negative: money in their
    /// favour); <see cref="Available"/> what they can still put on the account; <see cref="DueSince"/> when the oldest unpaid charge fell due,
    /// if it is overdue. A customer without an account is shown with <see cref="HasAccount"/> false, no credit and a zero balance.
    /// </summary>
    public sealed record CustomerAccountResult(
        Guid CustomerId,
        bool HasAccount,
        decimal CreditLimit,
        int DaysToPay,
        decimal Balance,
        decimal Available,
        decimal InFavour,
        decimal Overdue,
        DateTime? OldestUnpaidAt,
        DateTime? DueSince)
    {
        public bool IsOverdue => DueSince is not null;

        /// <summary>MISS-12c: the opening balance was entered (it is entered once).</summary>
        public bool HasOpening { get; init; }
    }

    /// <summary>One line of a statement: the entry and the balance right after it.</summary>
    public sealed record AccountStatementLine(
        Guid EntryId,
        DateTime At,
        AccountEntryKindContract Kind,
        decimal Amount,
        decimal BalanceAfter,
        string? ReferenceType,
        Guid? ReferenceId,
        Guid? SaleId,
        string? Note,
        string? RecordedBy);

    /// <summary>A customer's statement for a period: the balance before it, its entries oldest first, the balance at its end.</summary>
    public sealed record AccountStatementResult(
        Guid CustomerId,
        DateTime From,
        DateTime To,
        decimal OpeningBalance,
        IReadOnlyList<AccountStatementLine> Lines,
        decimal ClosingBalance);

    /// <summary>MISS-12c: how money is received for an account or paid out of it at the cash desk (the till module's own methods).</summary>
    public enum AccountMoneyMethodContract
    {
        Cash = 1,
        Card = 2,
        BankTransfer = 3
    }

    /// <summary>MISS-12c: money received for or paid out of an account at the cash desk - its receipt number and the balance after it, or why not (nothing saved).</summary>
    public sealed record AccountCashDeskResult(bool IsSuccess, string? ReceiptNumber, decimal BalanceAfter, string? ErrorCode, string? ErrorMessage, string? DeviceNotice = null)
    {
        public static AccountCashDeskResult Success(string receiptNumber, decimal balanceAfter, string? deviceNotice = null)
            => new(true, receiptNumber, balanceAfter, null, null, deviceNotice);

        public static AccountCashDeskResult Failure(string errorCode, string errorMessage) => new(false, null, 0m, errorCode, errorMessage);
    }

    /// <summary>MISS-12c: the money that moved through all accounts in a period - received (payments, deposits) and paid back out.</summary>
    public sealed record AccountMoneyTotals(decimal Received, decimal PaidOut)
    {
        public decimal Net => Received - PaidOut;
    }

    /// <summary>
    /// Puts a sale (or the part of one) on the customer's account. <see cref="AllowOverLimit"/>: the seller holds the "over the limit"
    /// permission (the calling module checks it). Once per sale.
    /// </summary>
    public sealed record ChargeSaleToAccountRequest(Guid CustomerId, Guid SaleId, decimal Amount, bool AllowOverLimit = false, string? RecordedBy = null);

    /// <summary>
    /// Money received for the account, or money in the customer's favour given back. The reference (e.g. "payment" + a Payments ID) makes it
    /// idempotent: the same reference is refused with CustomerAccounts.Entry.DuplicateReference.
    /// </summary>
    public sealed record AccountMoneyRequest(Guid CustomerId, string ReferenceType, Guid ReferenceId, decimal Amount, string? Note = null, string? RecordedBy = null);

    /// <summary>
    /// A return of goods from <see cref="SaleId"/>: the part of <see cref="RefundAmount"/> that lowers what is owed goes to the account. MISS-12b:
    /// <see cref="KeepInFavour"/> - the customer keeps the whole refund on the account (what is above the debt stays in their favour).
    /// </summary>
    public sealed record AccountReturnRequest(Guid CustomerId, Guid SaleId, Guid ReturnId, decimal RefundAmount, string? RecordedBy = null, bool KeepInFavour = false);

    /// <summary>
    /// The outcome of a change to an account. <see cref="Amount"/> is what went on the account (for a return: the part that lowered what is
    /// owed, possibly 0 - the caller gives the rest back in cash or card).
    /// </summary>
    public sealed record AccountEntryOutcome(bool IsSuccess, Guid? EntryId, decimal Amount, decimal BalanceAfter, string? ErrorCode, string? ErrorMessage)
    {
        public static AccountEntryOutcome Success(Guid? entryId, decimal amount, decimal balanceAfter) => new(true, entryId, amount, balanceAfter, null, null);

        public static AccountEntryOutcome Failure(string errorCode, string errorMessage) => new(false, null, 0m, 0m, errorCode, errorMessage);
    }
}

namespace CustomerAccounts.Contracts.Interfaces
{
    using CustomerAccounts.Contracts.Models;

    /// <summary>
    /// Read access to customers' accounts (MISS-12) for other modules (the till, the Customers screen). Implemented by
    /// CustomerAccounts.Infrastructure.Services.CustomerAccountReader. Fully offline.
    /// </summary>
    public interface ICustomerAccountReader
    {
        /// <summary>The customer's account (a customer without one is shown with no credit and nothing owed).</summary>
        Task<CustomerAccountResult> GetAccountAsync(Guid customerId, CancellationToken cancellationToken = default);

        /// <summary>The accounts of these customers (those without an account are left out); every account when <paramref name="customerIds"/> is null.</summary>
        Task<IReadOnlyList<CustomerAccountResult>> GetAccountsAsync(IReadOnlyCollection<Guid>? customerIds = null, CancellationToken cancellationToken = default);

        /// <summary>The customer's statement between two times (UTC, <paramref name="to"/> excluded).</summary>
        Task<AccountStatementResult> GetStatementAsync(Guid customerId, DateTime from, DateTime to, CancellationToken cancellationToken = default);

        /// <summary>How much of a refund from <paramref name="saleId"/> would go to the account (the rest is given back in cash or card).</summary>
        Task<decimal> GetReturnAccountPartAsync(Guid customerId, Guid saleId, decimal refundAmount, CancellationToken cancellationToken = default);

        /// <summary>MISS-12c: the money received for and paid out of all accounts between two times (UTC, both included).</summary>
        Task<AccountMoneyTotals> GetMoneyBetweenAsync(DateTime from, DateTime to, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Changes customers' accounts from another module's operation (the till's checkout, a refund, a payment received) - inside that
    /// operation's transaction, for a user it already authorized. Implemented by CustomerAccounts.Infrastructure.Services.CustomerAccountLedger.
    /// </summary>
    public interface ICustomerAccountLedger
    {
        Task<AccountEntryOutcome> ChargeSaleAsync(ChargeSaleToAccountRequest request, CancellationToken cancellationToken = default);

        Task<AccountEntryOutcome> ReceivePaymentAsync(AccountMoneyRequest request, CancellationToken cancellationToken = default);

        /// <summary>Puts the part of the refund that lowers what is owed on the account; succeeds with Amount 0 when none of it does.</summary>
        Task<AccountEntryOutcome> RecordReturnAsync(AccountReturnRequest request, CancellationToken cancellationToken = default);

        Task<AccountEntryOutcome> PayOutAsync(AccountMoneyRequest request, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// MISS-12d: the customer's short statement on this computer's receipt printer (the till's "Print statement", for the customer attached
    /// to its sale - the till checks its own permission first). Succeeds, or says why not in a plain sentence.
    /// </summary>
    public interface IAccountStatementSlips
    {
        Task<(bool IsSuccess, string? ErrorMessage)> PrintShortAsync(Guid customerId, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// MISS-12c (owner, 2026-12-10): the cash desk that takes money for an account and pays it out - implemented by the TILL module (POS), which
    /// records the payment, moves the cash in this computer's drawer and prints the receipt, in one transaction. The Customer accounts screen
    /// uses it when the till is installed; this module never depends on the till.
    /// </summary>
    public interface IAccountCashDesk
    {
        /// <summary>The signed-in person may take and pay out money here (the till's own permission).</summary>
        Task<bool> CanUseAsync(CancellationToken cancellationToken = default);

        /// <summary>A payment or deposit received for the customer's account; anything above what they owe stays in their favour.</summary>
        Task<AccountCashDeskResult> ReceiveAsync(Guid customerId, decimal amount, AccountMoneyMethodContract method, string? note = null,
            CancellationToken cancellationToken = default);

        /// <summary>Money in the customer's favour given back to them (never more than what is in their favour).</summary>
        Task<AccountCashDeskResult> PayOutAsync(Guid customerId, decimal amount, AccountMoneyMethodContract method, string? note = null,
            CancellationToken cancellationToken = default);
    }
}
