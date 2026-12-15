using Platform.Core.Results;

namespace Accounting.Domain.ValueObjects
{
    public readonly record struct SupplierAccountId(Guid Value)
    {
        public static SupplierAccountId New() => new(Guid.NewGuid());
        public override string ToString() => Value.ToString();
    }

    public readonly record struct SupplierEntryId(Guid Value)
    {
        public static SupplierEntryId New() => new(Guid.NewGuid());
        public override string ToString() => Value.ToString();
    }
}

namespace Accounting.Domain.Enums
{
    /// <summary>
    /// What an entry on a supplier's account is (MISS-13c). A positive amount raises what the shop owes the supplier, a negative one lowers
    /// it (below zero the supplier holds money in the shop's favour).
    /// </summary>
    public enum SupplierEntryKind
    {
        /// <summary>What the shop already owed (positive) or had in its favour (negative) when it started keeping supplier accounts - once.</summary>
        Opening = 1,

        /// <summary>Goods of a purchase order received (positive), at the order's unit costs.</summary>
        Received = 2,

        /// <summary>Goods sent back to the supplier (negative), at the order's unit costs.</summary>
        Returned = 3,

        /// <summary>Money paid to the supplier (negative): cash from this computer's drawer, a bank transfer or another way.</summary>
        Payment = 4
    }
}

namespace Accounting.Domain.Entities
{
    using Accounting.Domain.Enums;
    using Accounting.Domain.ValueObjects;

    /// <summary>
    /// What the shop owes one supplier (aggregate root, MISS-13c; owner 2026-12-12): opening balance + goods received - goods returned -
    /// payments. The balance is kept on the account with every entry (like a customer's account), so a payment never needs the whole history.
    /// A payment above what is owed stays in the shop's favour. The supplier is a plain ID (Suppliers owns suppliers); what an entry is for is a
    /// plain reference ("delivery" / "supplier-return" + an ID from Purchasing) and the document's number, never another module's type.
    /// </summary>
    public sealed class SupplierAccount
    {
        public const decimal MaxAmount = 100_000_000m;
        public const int MaxNoteLength = 200;
        public const int MaxPersonLength = 100;
        public const int MaxReferenceTypeLength = 50;
        public const int MaxDocumentLength = 40;

        private readonly List<SupplierEntry> _entries = [];

        private SupplierAccount() { }

        public SupplierAccountId Id { get; private set; }

        /// <summary>The supplier (Suppliers module), one account per supplier.</summary>
        public Guid SupplierId { get; private set; }

        /// <summary>What the shop owes the supplier now (negative: money in the shop's favour).</summary>
        public decimal Balance { get; private set; }

        public bool HasOpening { get; private set; }

        /// <summary>How many entries the account has; each entry takes the next number, so a statement keeps their order.</summary>
        public int EntryCount { get; private set; }

        public DateTime CreatedAt { get; private set; }
        public DateTime UpdatedAt { get; private set; }

        /// <summary>The entries added while the account is loaded (earlier ones are read by the repository when needed).</summary>
        public IReadOnlyCollection<SupplierEntry> Entries => _entries;

        public decimal Owed => Balance > 0m ? Balance : 0m;
        public decimal InFavour => Balance < 0m ? -Balance : 0m;

        public static Result<SupplierAccount> Open(Guid supplierId, DateTime at)
        {
            if (supplierId == Guid.Empty)
                return Result.Failure<SupplierAccount>(Error.Validation("Accounting.SupplierAccount.SupplierRequired", "A supplier is required."));
            return Result.Success(new SupplierAccount { Id = SupplierAccountId.New(), SupplierId = supplierId, CreatedAt = at, UpdatedAt = at });
        }

        /// <summary>What the shop already owed (positive) or had in its favour (negative) when it started keeping supplier accounts - once.</summary>
        public Result<SupplierEntry> SetOpening(decimal amount, string? note, string? by, DateTime at)
        {
            if (HasOpening)
                return Result.Failure<SupplierEntry>(Error.Conflict("Accounting.SupplierAccount.OpeningAlreadySet", "The opening balance of this supplier was already entered."));
            if (amount == 0m)
                return Result.Failure<SupplierEntry>(Error.Validation("Accounting.SupplierAccount.OpeningZero", "The opening balance cannot be zero."));
            var valid = Amount(Math.Abs(amount));
            if (valid.IsFailure) return Result.Failure<SupplierEntry>(valid.Error);

            var added = Add(SupplierEntryKind.Opening, amount, null, null, null, null, note, by, at);
            if (added.IsSuccess) HasOpening = true;
            return added;
        }

        /// <summary>Goods received from a purchase order: the shop owes their value (rounded to 2 decimals).</summary>
        public Result<SupplierEntry> RecordReceived(decimal amount, string referenceType, Guid referenceId, string? document, string? by, DateTime at)
            => Goods(SupplierEntryKind.Received, amount, referenceType, referenceId, document, by, at);

        /// <summary>Goods sent back: their value comes off what is owed (rounded to 2 decimals).</summary>
        public Result<SupplierEntry> RecordReturned(decimal amount, string referenceType, Guid referenceId, string? document, string? by, DateTime at)
            => Goods(SupplierEntryKind.Returned, amount, referenceType, referenceId, document, by, at);

        /// <summary>Money paid to the supplier; anything above what is owed stays in the shop's favour. "Other" needs a note saying how.</summary>
        public Result<SupplierEntry> Pay(decimal amount, AccountingPaymentMethod method, string? note, string? by, DateTime at)
        {
            var valid = Amount(amount);
            if (valid.IsFailure) return Result.Failure<SupplierEntry>(valid.Error);
            if (decimal.Round(amount, 2) != amount)
                return Result.Failure<SupplierEntry>(Error.Validation("Accounting.SupplierPayment.AmountDecimals", "The amount has at most 2 decimals."));
            if (!Enum.IsDefined(method))
                return Result.Failure<SupplierEntry>(Error.Validation("Accounting.SupplierPayment.MethodInvalid", "Choose how the supplier was paid: cash, bank transfer or other."));
            if (method == AccountingPaymentMethod.Other && string.IsNullOrWhiteSpace(note))
                return Result.Failure<SupplierEntry>(Error.Validation("Accounting.SupplierPayment.NoteRequired", "Say in the note how the supplier was paid."));

            return Add(SupplierEntryKind.Payment, -amount, null, null, null, method, note, by, at);
        }

        private Result<SupplierEntry> Goods(SupplierEntryKind kind, decimal amount, string referenceType, Guid referenceId, string? document, string? by, DateTime at)
        {
            var rounded = decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
            var valid = Amount(rounded);
            if (valid.IsFailure) return Result.Failure<SupplierEntry>(valid.Error);
            if (string.IsNullOrWhiteSpace(referenceType) || referenceId == Guid.Empty)
                return Result.Failure<SupplierEntry>(Error.Validation("Accounting.SupplierEntry.ReferenceRequired", "The goods need the document they came with."));

            return Add(kind, kind == SupplierEntryKind.Returned ? -rounded : rounded, referenceType.Trim().ToLowerInvariant(), referenceId, document, null, null, by, at);
        }

        private Result<SupplierEntry> Add(SupplierEntryKind kind, decimal amount, string? referenceType, Guid? referenceId, string? document,
            AccountingPaymentMethod? method, string? note, string? by, DateTime at)
        {
            var cleanNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
            if (cleanNote is { Length: > MaxNoteLength })
                return Result.Failure<SupplierEntry>(Error.Validation("Accounting.SupplierEntry.NoteTooLong", $"The note is at most {MaxNoteLength} characters."));
            if (referenceType is { Length: > MaxReferenceTypeLength })
                return Result.Failure<SupplierEntry>(Error.Validation("Accounting.SupplierEntry.ReferenceTooLong", "The reference type is too long."));
            var cleanDocument = string.IsNullOrWhiteSpace(document) ? null : document.Trim();
            if (cleanDocument is { Length: > MaxDocumentLength }) cleanDocument = cleanDocument[..MaxDocumentLength];
            var person = string.IsNullOrWhiteSpace(by) ? null : by.Trim();
            if (person is { Length: > MaxPersonLength }) person = person[..MaxPersonLength];

            Balance += amount;
            EntryCount++;
            UpdatedAt = at;
            var entry = new SupplierEntry(SupplierEntryId.New(), Id, EntryCount, kind, amount, Balance, referenceType, referenceId, cleanDocument, method, cleanNote, person, at);
            _entries.Add(entry);
            return Result.Success(entry);
        }

        private static Result Amount(decimal amount)
        {
            if (amount <= 0m)
                return Result.Failure(Error.Validation("Accounting.SupplierEntry.AmountInvalid", "The amount must be greater than zero."));
            if (amount > MaxAmount)
                return Result.Failure(Error.Validation("Accounting.SupplierEntry.AmountTooLarge", "The amount is too large."));
            return Result.Success();
        }
    }

    /// <summary>One line of a supplier's account: what it is, the amount (signed, see <see cref="SupplierEntryKind"/>) and the balance after it.</summary>
    public sealed class SupplierEntry
    {
        private SupplierEntry() { }

        internal SupplierEntry(SupplierEntryId id, SupplierAccountId accountId, int number, SupplierEntryKind kind, decimal amount, decimal balanceAfter,
            string? referenceType, Guid? referenceId, string? document, AccountingPaymentMethod? method, string? note, string? recordedBy, DateTime recordedAt)
        {
            (Id, AccountId, Number, Kind, Amount, BalanceAfter) = (id, accountId, number, kind, amount, balanceAfter);
            (ReferenceType, ReferenceId, Document, Method, Note, RecordedBy, RecordedAt) = (referenceType, referenceId, document, method, note, recordedBy, recordedAt);
        }

        public SupplierEntryId Id { get; private set; }
        public SupplierAccountId AccountId { get; private set; }
        public int Number { get; private set; }
        public SupplierEntryKind Kind { get; private set; }
        public decimal Amount { get; private set; }
        public decimal BalanceAfter { get; private set; }
        public string? ReferenceType { get; private set; }
        public Guid? ReferenceId { get; private set; }

        /// <summary>The purchase order's or the return's number ("PO-000012", "RT-20261210-1A2B3C").</summary>
        public string? Document { get; private set; }

        /// <summary>How a payment was made (payments only).</summary>
        public AccountingPaymentMethod? Method { get; private set; }

        public string? Note { get; private set; }
        public string? RecordedBy { get; private set; }
        public DateTime RecordedAt { get; private set; }

        /// <summary>A payment's number on screen and in the drawer: "SP-" and the first 8 characters of the ID.</summary>
        public string PaymentNumber => "SP-" + Id.Value.ToString("N")[..8].ToUpperInvariant();
    }
}
