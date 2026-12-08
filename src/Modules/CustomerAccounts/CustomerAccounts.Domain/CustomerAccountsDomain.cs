using Platform.Core.Results;

namespace CustomerAccounts.Domain.ValueObjects
{
    public readonly record struct CustomerAccountId(Guid Value)
    {
        public static CustomerAccountId New() => new(Guid.NewGuid());
        public static CustomerAccountId Empty => new(Guid.Empty);
        public override string ToString() => Value.ToString();
    }

    public readonly record struct AccountEntryId(Guid Value)
    {
        public static AccountEntryId New() => new(Guid.NewGuid());
        public static AccountEntryId Empty => new(Guid.Empty);
        public override string ToString() => Value.ToString();
    }
}

namespace CustomerAccounts.Domain.Enums
{
    /// <summary>
    /// What an entry on a customer's account is (MISS-12). The sign of the entry's amount says which way it moves the balance: a positive
    /// amount raises what the customer owes, a negative one lowers it (or puts money in the customer's favour).
    /// </summary>
    public enum AccountEntryKind
    {
        /// <summary>What the customer already owed (positive) or had in their favour (negative) when the shop started using accounts - once.</summary>
        Opening = 1,

        /// <summary>A sale, or the part of one, put on the account (positive). Spending money kept on the account is the same entry.</summary>
        Sale = 2,

        /// <summary>Money received from the customer for the account (negative): paying what is owed, or a deposit kept in their favour.</summary>
        Payment = 3,

        /// <summary>Goods of a sale on account brought back (negative): the return lowers what is owed first (owner, 2026-12-07).</summary>
        Return = 4,

        /// <summary>Money in the customer's favour given back to them in cash or card (positive, never more than what is in their favour).</summary>
        PaidOut = 5
    }
}

namespace CustomerAccounts.Domain.Entities
{
    using CustomerAccounts.Domain.Enums;
    using CustomerAccounts.Domain.ValueObjects;

    /// <summary>
    /// A customer's account with the shop (aggregate root, MISS-12): the credit limit, the days the customer has to pay, the balance and the
    /// entries that make it.
    ///
    /// The balance is what the customer owes: above zero they owe the shop, below zero the shop holds money in their favour. It is kept on the
    /// account with every entry (like the cash drawer's total), so taking one more sale never needs the whole history. The customer is a plain
    /// ID (Customers owns customers); what an entry is for is a plain reference (e.g. "sale" + a Sales ID), never another module's type.
    ///
    /// Payments and returns pay off the OLDEST charges first: <see cref="OldestUnpaidAt"/> is the date of the oldest charge not yet paid off,
    /// and the account is overdue once that date is more than <see cref="DaysToPay"/> days ago.
    /// </summary>
    public sealed class CustomerAccount
    {
        public const int DefaultDaysToPay = 30;
        public const int MaxDaysToPay = 365;
        public const decimal MaxAmount = 100_000_000m;
        public const int MaxPersonLength = 100;
        public const int MaxNoteLength = 200;
        public const int MaxReferenceTypeLength = 50;

        private readonly List<AccountEntry> _entries = [];

        private CustomerAccount() { }

        public CustomerAccountId Id { get; private set; }

        /// <summary>The customer (Customers module), one account per customer.</summary>
        public Guid CustomerId { get; private set; }

        /// <summary>How much the customer may owe. Zero (the start) means no credit: the customer can only spend money in their favour.</summary>
        public decimal CreditLimit { get; private set; }

        public int DaysToPay { get; private set; } = DefaultDaysToPay;

        /// <summary>What the customer owes now (negative: money in their favour).</summary>
        public decimal Balance { get; private set; }

        /// <summary>The sum of everything that lowered the balance (payments, returns, an opening in the customer's favour), as a positive number.</summary>
        public decimal TotalCredited { get; private set; }

        /// <summary>When the oldest charge that is not paid off yet was made; null when nothing is owed.</summary>
        public DateTime? OldestUnpaidAt { get; private set; }

        /// <summary>Whether the opening balance was entered (it can be entered once).</summary>
        public bool HasOpening { get; private set; }

        /// <summary>How many entries the account has; each entry takes the next number, so a statement keeps their order.</summary>
        public int EntryCount { get; private set; }

        public DateTime CreatedAt { get; private set; }
        public DateTime UpdatedAt { get; private set; }
        public string? UpdatedBy { get; private set; }

        /// <summary>The entries added while the account is loaded (earlier ones are read by the repository when needed).</summary>
        public IReadOnlyCollection<AccountEntry> Entries => _entries;

        /// <summary>What the customer can still put on the account: the limit less what they owe (more when money is in their favour).</summary>
        public decimal Available => Math.Max(0m, CreditLimit - Balance);

        /// <summary>Money the shop holds for the customer.</summary>
        public decimal InFavour => Balance < 0m ? -Balance : 0m;

        public static Result<CustomerAccount> Open(Guid customerId, DateTime at)
        {
            if (customerId == Guid.Empty)
                return Result.Failure<CustomerAccount>(Error.Validation("CustomerAccounts.Account.CustomerRequired", "A customer is required."));

            return Result.Success(new CustomerAccount
            {
                Id = CustomerAccountId.New(),
                CustomerId = customerId,
                CreditLimit = 0m,
                DaysToPay = DefaultDaysToPay,
                CreatedAt = at,
                UpdatedAt = at
            });
        }

        /// <summary>The account is overdue on <paramref name="now"/> when its oldest unpaid charge is older than the days to pay.</summary>
        public bool IsOverdue(DateTime now) => DueSince(now) is not null;

        /// <summary>When the oldest unpaid charge fell due, if that is already past on <paramref name="now"/>; otherwise null.</summary>
        public DateTime? DueSince(DateTime now)
            => Balance > 0m && OldestUnpaidAt is { } oldest && oldest.AddDays(DaysToPay) < now ? oldest.AddDays(DaysToPay) : null;

        /// <summary>Sets the credit limit and the days to pay (a manager's decision; the limit may be set below what is owed now).</summary>
        public Result SetTerms(decimal creditLimit, int daysToPay, string? by, DateTime at)
        {
            if (creditLimit < 0m)
                return Result.Failure(Error.Validation("CustomerAccounts.Account.LimitNegative", "The credit limit cannot be negative."));
            if (creditLimit > MaxAmount)
                return Result.Failure(Error.Validation("CustomerAccounts.Account.LimitTooLarge", "The credit limit is too large."));
            if (decimal.Round(creditLimit, 2) != creditLimit)
                return Result.Failure(Error.Validation("CustomerAccounts.Account.LimitDecimals", "The credit limit has at most 2 decimals."));
            if (daysToPay < 1 || daysToPay > MaxDaysToPay)
                return Result.Failure(Error.Validation("CustomerAccounts.Account.DaysInvalid", $"The days to pay must be between 1 and {MaxDaysToPay}."));
            var person = Person(by);
            if (person.IsFailure) return person;

            CreditLimit = creditLimit;
            DaysToPay = daysToPay;
            Touch(by, at);
            return Result.Success();
        }

        /// <summary>
        /// What the customer already owed (positive) or had in their favour (negative) when the shop started keeping accounts - once per
        /// account (owner, 2026-12-07: for shops leaving a paper notebook). It is dated now and is not held to the credit limit.
        /// </summary>
        public Result<AccountEntry> SetOpening(decimal amount, string? note, string? by, DateTime at, IReadOnlyCollection<AccountEntry> earlierCharges)
        {
            if (HasOpening)
                return Result.Failure<AccountEntry>(Error.Conflict("CustomerAccounts.Account.OpeningAlreadySet", "The opening balance of this account was already entered."));
            if (amount == 0m)
                return Result.Failure<AccountEntry>(Error.Validation("CustomerAccounts.Account.OpeningZero", "The opening balance cannot be zero."));

            var added = Add(AccountEntryKind.Opening, amount, null, null, null, note, by, at, earlierCharges);
            if (added.IsSuccess) HasOpening = true;
            return added;
        }

        /// <summary>
        /// Puts a sale (or the part of one) on the account. Money in the customer's favour is spent first; beyond it the customer needs credit:
        /// a sale that would take the balance above the limit is refused unless <paramref name="allowOverLimit"/> (the seller holds the
        /// "over the limit" permission, checked by the caller).
        /// </summary>
        public Result<AccountEntry> ChargeSale(decimal amount, Guid saleId, bool allowOverLimit, string? by, DateTime at)
        {
            var positive = Positive(amount);
            if (positive.IsFailure) return Result.Failure<AccountEntry>(positive.Error);

            var after = Balance + positive.Value;
            if (after > 0m && after > CreditLimit && !allowOverLimit)
            {
                return Result.Failure<AccountEntry>(CreditLimit == 0m
                    ? Error.Conflict("CustomerAccounts.Charge.NoCredit", InFavour > 0m
                        ? $"This customer has no credit; only the {Money(InFavour)} in their favour can be used."
                        : "This customer has no credit. A manager sets a credit limit on the Customers screen.")
                    : Error.Conflict("CustomerAccounts.Charge.OverLimit",
                        $"This would take the customer over their credit limit of {Money(CreditLimit)}: {Money(Available)} is available."));
            }

            return Add(AccountEntryKind.Sale, positive.Value, "sale", saleId, saleId, null, by, at, []);   // the sale also as SaleId, like a return (statements)
        }

        /// <summary>Money received from the customer: it pays what is owed (oldest first) and anything above stays in their favour.</summary>
        public Result<AccountEntry> ReceivePayment(decimal amount, string referenceType, Guid referenceId, string? note, string? by, DateTime at,
            IReadOnlyCollection<AccountEntry> earlierCharges)
        {
            var positive = Positive(amount);
            if (positive.IsFailure) return Result.Failure<AccountEntry>(positive.Error);
            var reference = Reference(referenceType, referenceId);
            if (reference.IsFailure) return Result.Failure<AccountEntry>(reference.Error);

            return Add(AccountEntryKind.Payment, -positive.Value, reference.Value, referenceId, null, note, by, at, earlierCharges);
        }

        /// <summary>
        /// The part of a refund that goes to the account (owner, 2026-12-07: a return lowers what is owed first): at most what the customer
        /// owes now and what is left of the sale's charge on the account; the rest is given back in cash or card by the caller.
        /// </summary>
        public decimal AccountPartOfReturn(decimal refund, decimal chargedOnSale, decimal returnedToAccountBefore)
        {
            if (refund <= 0m) return 0m;
            var leftOfSale = Math.Max(0m, chargedOnSale - returnedToAccountBefore);
            return decimal.Round(Math.Min(refund, Math.Min(leftOfSale, Math.Max(0m, Balance))), 4, MidpointRounding.AwayFromZero);
        }

        /// <summary>
        /// Records the part of a return that lowers what is owed (see <see cref="AccountPartOfReturn"/>). MISS-12b: with
        /// <paramref name="keepInFavour"/> the whole refund is kept on the account (the customer chose store credit): what is above the debt stays
        /// in their favour.
        /// </summary>
        public Result<AccountEntry> Return(decimal amount, Guid saleId, Guid returnId, string? by, DateTime at, IReadOnlyCollection<AccountEntry> earlierCharges,
            bool keepInFavour = false)
        {
            var positive = Positive(amount);
            if (positive.IsFailure) return Result.Failure<AccountEntry>(positive.Error);
            if (saleId == Guid.Empty || returnId == Guid.Empty)
                return Result.Failure<AccountEntry>(Error.Validation("CustomerAccounts.Return.ReferenceRequired", "The sale and the return are required."));
            if (!keepInFavour && positive.Value > Math.Max(0m, Balance))
                return Result.Failure<AccountEntry>(Error.Conflict("CustomerAccounts.Return.MoreThanOwed",
                    $"Only what the customer owes ({Money(Math.Max(0m, Balance))}) can be taken off the account."));

            return Add(AccountEntryKind.Return, -positive.Value, "return", returnId, saleId, null, by, at, earlierCharges);
        }

        /// <summary>Gives money in the customer's favour back to them (never more than what is in their favour).</summary>
        public Result<AccountEntry> PayOut(decimal amount, string referenceType, Guid referenceId, string? note, string? by, DateTime at)
        {
            var positive = Positive(amount);
            if (positive.IsFailure) return Result.Failure<AccountEntry>(positive.Error);
            var reference = Reference(referenceType, referenceId);
            if (reference.IsFailure) return Result.Failure<AccountEntry>(reference.Error);
            if (positive.Value > InFavour)
                return Result.Failure<AccountEntry>(Error.Conflict("CustomerAccounts.PayOut.MoreThanInFavour",
                    $"Only the money in the customer's favour ({Money(InFavour)}) can be given back."));

            return Add(AccountEntryKind.PaidOut, positive.Value, reference.Value, referenceId, null, note, by, at, []);
        }

        /// <summary>
        /// The part of the balance that is overdue on <paramref name="now"/>: charges made more than the days to pay ago, less everything
        /// credited (the oldest charges are paid off first). <paramref name="charges"/> = the account's charges (positive entries).
        /// </summary>
        public decimal OverdueAmount(IEnumerable<AccountEntry> charges, DateTime now)
        {
            if (Balance <= 0m) return 0m;
            var cutoff = now.AddDays(-DaysToPay);
            var due = charges.Where(c => c.Amount > 0m && c.RecordedAt < cutoff).Sum(c => c.Amount);
            return Math.Min(Balance, Math.Max(0m, due - TotalCredited));
        }

        private Result<AccountEntry> Add(AccountEntryKind kind, decimal signedAmount, string? referenceType, Guid? referenceId, Guid? saleId,
            string? note, string? by, DateTime at, IReadOnlyCollection<AccountEntry> earlierCharges)
        {
            if (Math.Abs(signedAmount) > MaxAmount)
                return Result.Failure<AccountEntry>(Error.Validation("CustomerAccounts.Entry.TooLarge", "The amount is too large."));
            if (note is not null && note.Trim().Length > MaxNoteLength)
                return Result.Failure<AccountEntry>(Error.Validation("CustomerAccounts.Entry.NoteTooLong", $"The note cannot exceed {MaxNoteLength} characters."));
            var person = Person(by);
            if (person.IsFailure) return Result.Failure<AccountEntry>(person.Error);

            var rounded = decimal.Round(signedAmount, 4, MidpointRounding.AwayFromZero);
            var before = Balance;
            Balance = before + rounded;
            if (rounded < 0m) TotalCredited -= rounded;

            EntryCount++;
            var entry = new AccountEntry(Id, EntryCount, kind, rounded, Balance, referenceType, referenceId, saleId, Clean(note), Clean(by), at);
            _entries.Add(entry);

            if (Balance <= 0m) OldestUnpaidAt = null;
            else if (rounded > 0m && before <= 0m) OldestUnpaidAt = at;   // a new debt starts with this charge
            else if (rounded < 0m) OldestUnpaidAt = OldestUnpaid(earlierCharges.Concat(_entries));

            Touch(by, at);
            return Result.Success(entry);
        }

        /// <summary>The oldest charge not paid off when everything credited pays the oldest charges first.</summary>
        private DateTime? OldestUnpaid(IEnumerable<AccountEntry> charges)
        {
            var paid = TotalCredited;
            foreach (var charge in charges.Where(c => c.Amount > 0m).DistinctBy(c => c.Id).OrderBy(c => c.Number))
            {
                if (paid < charge.Amount) return charge.RecordedAt;
                paid -= charge.Amount;
            }

            return OldestUnpaidAt;   // the charges were not all given: keep what was known
        }

        private void Touch(string? by, DateTime at)
        {
            UpdatedAt = at;
            UpdatedBy = Clean(by);
        }

        private static Result<decimal> Positive(decimal amount)
        {
            if (amount <= 0m)
                return Result.Failure<decimal>(Error.Validation("CustomerAccounts.Entry.AmountInvalid", "The amount must be greater than zero."));
            if (amount > MaxAmount)
                return Result.Failure<decimal>(Error.Validation("CustomerAccounts.Entry.TooLarge", "The amount is too large."));
            return Result.Success(decimal.Round(amount, 4, MidpointRounding.AwayFromZero));
        }

        private static Result<string> Reference(string? referenceType, Guid referenceId)
        {
            if (string.IsNullOrWhiteSpace(referenceType) || referenceId == Guid.Empty)
                return Result.Failure<string>(Error.Validation("CustomerAccounts.Entry.ReferenceRequired", "A reference (type and ID) is required."));
            if (referenceType.Trim().Length > MaxReferenceTypeLength)
                return Result.Failure<string>(Error.Validation("CustomerAccounts.Entry.ReferenceTypeTooLong", $"The reference type cannot exceed {MaxReferenceTypeLength} characters."));
            return Result.Success(referenceType.Trim().ToLowerInvariant());
        }

        private static Result Person(string? by)
            => by is not null && by.Trim().Length > MaxPersonLength
                ? Result.Failure(Error.Validation("CustomerAccounts.Entry.PersonTooLong", $"The user name cannot exceed {MaxPersonLength} characters."))
                : Result.Success();

        internal static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        public static string Money(decimal amount) => amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>One entry on a customer's account (child of <see cref="CustomerAccount"/>). Immutable once recorded.</summary>
    public sealed class AccountEntry
    {
        private AccountEntry() { }

        internal AccountEntry(CustomerAccountId accountId, int number, AccountEntryKind kind, decimal amount, decimal balanceAfter, string? referenceType, Guid? referenceId,
            Guid? saleId, string? note, string? recordedBy, DateTime recordedAt)
        {
            Id = AccountEntryId.New();
            AccountId = accountId;
            Number = number;
            Kind = kind;
            Amount = amount;
            BalanceAfter = balanceAfter;
            ReferenceType = referenceType;
            ReferenceId = referenceId;
            SaleId = saleId;
            Note = note;
            RecordedBy = recordedBy;
            RecordedAt = recordedAt;
        }

        public AccountEntryId Id { get; private set; }
        public CustomerAccountId AccountId { get; private set; }

        /// <summary>The entry's place on the account (1, 2, 3 ...): statements are in this order.</summary>
        public int Number { get; private set; }

        public AccountEntryKind Kind { get; private set; }

        /// <summary>Signed: positive raises what the customer owes, negative lowers it.</summary>
        public decimal Amount { get; private set; }

        /// <summary>The account's balance right after this entry (a statement reads it, never adds up the whole history).</summary>
        public decimal BalanceAfter { get; private set; }

        /// <summary>What the entry is for, e.g. "sale" + a Sales ID, "return" + a return ID, or a payment's reference. Null for the opening.</summary>
        public string? ReferenceType { get; private set; }

        public Guid? ReferenceId { get; private set; }

        /// <summary>For a return: the sale it returns from.</summary>
        public Guid? SaleId { get; private set; }

        public string? Note { get; private set; }
        public string? RecordedBy { get; private set; }
        public DateTime RecordedAt { get; private set; }
    }
}
