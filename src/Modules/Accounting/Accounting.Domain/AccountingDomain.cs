using Platform.Core.Results;

namespace Accounting.Domain.ValueObjects
{
    public readonly record struct ExpenseId(Guid Value)
    {
        public static ExpenseId New() => new(Guid.NewGuid());
        public override string ToString() => Value.ToString();
    }

    public readonly record struct ExpenseCategoryId(Guid Value)
    {
        public static ExpenseCategoryId New() => new(Guid.NewGuid());
        public override string ToString() => Value.ToString();
    }
}

namespace Accounting.Domain.Enums
{
    /// <summary>How an expense was paid (MISS-13, owner 2026-12-12): cash out of this computer's drawer shift, a bank transfer, or another way.</summary>
    public enum AccountingPaymentMethod
    {
        /// <summary>Taken out of the open drawer shift of this computer (a Pay out movement with the expense as its reason).</summary>
        Cash = 1,

        BankTransfer = 2,

        /// <summary>Any other way (a card, a cheque, the owner's own pocket...): the note says how.</summary>
        Other = 3
    }
}

namespace Accounting.Domain.Entities
{
    using Accounting.Domain.Enums;
    using Accounting.Domain.ValueObjects;

    /// <summary>
    /// A kind of expense - rent, salaries, electricity... (MISS-13b). The shop starts with a list it can change: names can be changed and a
    /// category no longer used is hidden (never deleted: earlier expenses keep it).
    /// </summary>
    public sealed class ExpenseCategory
    {
        public const int MaxNameLength = 60;

        private ExpenseCategory() { }

        public ExpenseCategoryId Id { get; private set; }
        public string Name { get; private set; } = string.Empty;
        public bool IsActive { get; private set; }

        /// <summary>The place in the list (the starting list keeps its order; new categories go to the end).</summary>
        public int SortOrder { get; private set; }

        public DateTime CreatedAt { get; private set; }
        public DateTime UpdatedAt { get; private set; }

        public static Result<ExpenseCategory> Create(string? name, int sortOrder, DateTime at)
        {
            var clean = CleanName(name);
            if (clean.IsFailure) return Result.Failure<ExpenseCategory>(clean.Error);

            return Result.Success(new ExpenseCategory
            {
                Id = ExpenseCategoryId.New(),
                Name = clean.Value,
                IsActive = true,
                SortOrder = sortOrder,
                CreatedAt = at,
                UpdatedAt = at
            });
        }

        public Result Rename(string? name, DateTime at)
        {
            var clean = CleanName(name);
            if (clean.IsFailure) return Result.Failure(clean.Error);
            Name = clean.Value;
            UpdatedAt = at;
            return Result.Success();
        }

        /// <summary>Shows or hides the category in the list of new expenses (expenses already recorded keep it).</summary>
        public void SetActive(bool active, DateTime at)
        {
            if (IsActive == active) return;
            IsActive = active;
            UpdatedAt = at;
        }

        public static Result<string> CleanName(string? name)
        {
            var clean = name?.Trim() ?? string.Empty;
            if (clean.Length == 0)
                return Result.Failure<string>(Error.Validation("Accounting.Category.NameRequired", "Enter the category's name."));
            if (clean.Length > MaxNameLength)
                return Result.Failure<string>(Error.Validation("Accounting.Category.NameTooLong", $"The category's name is at most {MaxNameLength} characters."));
            return Result.Success(clean);
        }
    }

    /// <summary>
    /// Money the shop spent that is not goods for sale - rent, a salary, the electricity bill (MISS-13b, owner 2026-12-12): the day it is for,
    /// its category, the amount, how it was paid and a note.
    ///
    /// The amount and how it was paid never change once recorded (cash has left the drawer): a mistake is put right by cancelling the expense,
    /// with a reason, and recording it again. The day, the category and the note can be corrected. A cancelled expense stays in the list
    /// (marked) and counts for nothing.
    /// </summary>
    public sealed class Expense
    {
        public const decimal MaxAmount = 100_000_000m;
        public const int MaxNoteLength = 200;
        public const int MaxPersonLength = 100;

        private Expense() { }

        public ExpenseId Id { get; private set; }

        /// <summary>The day the expense is for (the shop's calendar day; it may be earlier than the day it was recorded).</summary>
        public DateOnly SpentOn { get; private set; }

        public ExpenseCategoryId CategoryId { get; private set; }
        public decimal Amount { get; private set; }
        public AccountingPaymentMethod Method { get; private set; }
        public string? Note { get; private set; }

        public DateTime RecordedAt { get; private set; }
        public string? RecordedBy { get; private set; }
        public DateTime UpdatedAt { get; private set; }

        public bool IsCancelled { get; private set; }
        public DateTime? CancelledAt { get; private set; }
        public string? CancelledBy { get; private set; }
        public string? CancelReason { get; private set; }

        /// <summary>The short number shown on screen and in the drawer's movements: "E-" and the first 8 characters of the ID.</summary>
        public string Number => NumberOf(Id.Value);

        public static string NumberOf(Guid id) => "E-" + id.ToString("N")[..8].ToUpperInvariant();

        /// <param name="today">The shop's calendar day now: an expense cannot be for a day still to come.</param>
        public static Result<Expense> Record(DateOnly spentOn, DateOnly today, ExpenseCategory category, decimal amount, AccountingPaymentMethod method,
            string? note, string? by, DateTime at)
        {
            if (!category.IsActive)
                return Result.Failure<Expense>(Error.Conflict("Accounting.Expense.CategoryInactive", $"The category '{category.Name}' is hidden. Choose another or show it again."));
            if (amount <= 0m)
                return Result.Failure<Expense>(Error.Validation("Accounting.Expense.AmountInvalid", "The amount must be greater than zero."));
            if (amount > MaxAmount)
                return Result.Failure<Expense>(Error.Validation("Accounting.Expense.AmountTooLarge", "The amount is too large."));
            if (decimal.Round(amount, 2) != amount)
                return Result.Failure<Expense>(Error.Validation("Accounting.Expense.AmountDecimals", "The amount has at most 2 decimals."));
            if (!Enum.IsDefined(method))
                return Result.Failure<Expense>(Error.Validation("Accounting.Expense.MethodInvalid", "Choose how the expense was paid: cash, bank transfer or other."));
            var day = Day(spentOn, today);
            if (day.IsFailure) return Result.Failure<Expense>(day.Error);
            var cleanNote = CleanNote(note);
            if (cleanNote.IsFailure) return Result.Failure<Expense>(cleanNote.Error);
            if (method == AccountingPaymentMethod.Other && cleanNote.Value is null)
                return Result.Failure<Expense>(Error.Validation("Accounting.Expense.NoteRequired", "Say in the note how the expense was paid."));

            return Result.Success(new Expense
            {
                Id = ExpenseId.New(),
                SpentOn = spentOn,
                CategoryId = category.Id,
                Amount = amount,
                Method = method,
                Note = cleanNote.Value,
                RecordedAt = at,
                RecordedBy = Person(by),
                UpdatedAt = at
            });
        }

        /// <summary>Corrects the day, the category or the note (the amount and how it was paid stay).</summary>
        public Result Correct(DateOnly spentOn, DateOnly today, ExpenseCategory category, string? note, DateTime at)
        {
            if (IsCancelled)
                return Result.Failure(Error.Conflict("Accounting.Expense.Cancelled", "This expense was cancelled; it can no longer be changed."));
            if (!category.IsActive && category.Id != CategoryId)
                return Result.Failure(Error.Conflict("Accounting.Expense.CategoryInactive", $"The category '{category.Name}' is hidden. Choose another or show it again."));
            var day = Day(spentOn, today);
            if (day.IsFailure) return day;
            var cleanNote = CleanNote(note);
            if (cleanNote.IsFailure) return Result.Failure(cleanNote.Error);
            if (Method == AccountingPaymentMethod.Other && cleanNote.Value is null)
                return Result.Failure(Error.Validation("Accounting.Expense.NoteRequired", "Say in the note how the expense was paid."));

            (SpentOn, CategoryId, Note, UpdatedAt) = (spentOn, category.Id, cleanNote.Value, at);
            return Result.Success();
        }

        /// <summary>Cancels the expense (a mistake, a refund of the bill...): it stays in the list, marked, and counts for nothing.</summary>
        public Result Cancel(string? reason, string? by, DateTime at)
        {
            if (IsCancelled)
                return Result.Failure(Error.Conflict("Accounting.Expense.AlreadyCancelled", "This expense was already cancelled."));
            var clean = reason?.Trim() ?? string.Empty;
            if (clean.Length == 0)
                return Result.Failure(Error.Validation("Accounting.Expense.CancelReasonRequired", "Say why the expense is cancelled."));
            if (clean.Length > MaxNoteLength)
                return Result.Failure(Error.Validation("Accounting.Expense.CancelReasonTooLong", $"The reason is at most {MaxNoteLength} characters."));

            (IsCancelled, CancelledAt, CancelledBy, CancelReason, UpdatedAt) = (true, at, Person(by), clean, at);
            return Result.Success();
        }

        private static Result Day(DateOnly spentOn, DateOnly today)
        {
            if (spentOn > today)
                return Result.Failure(Error.Validation("Accounting.Expense.DayInFuture", "An expense cannot be for a day still to come."));
            if (spentOn < today.AddYears(-10))
                return Result.Failure(Error.Validation("Accounting.Expense.DayTooOld", "That day is more than 10 years ago."));
            return Result.Success();
        }

        private static Result<string?> CleanNote(string? note)
        {
            var clean = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
            return clean is { Length: > MaxNoteLength }
                ? Result.Failure<string?>(Error.Validation("Accounting.Expense.NoteTooLong", $"The note is at most {MaxNoteLength} characters."))
                : Result.Success(clean);
        }

        private static string? Person(string? by)
        {
            var clean = string.IsNullOrWhiteSpace(by) ? null : by.Trim();
            return clean is { Length: > MaxPersonLength } ? clean[..MaxPersonLength] : clean;
        }
    }
}
