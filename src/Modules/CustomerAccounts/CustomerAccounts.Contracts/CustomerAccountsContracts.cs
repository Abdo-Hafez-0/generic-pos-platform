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
}
