namespace POS.Contracts.Models;

/// <summary>
/// MISS-12b: the attached customer's account as the till shows it (owner's choice: one line under the customer). <see cref="Balance"/> is
/// what they owe (negative: money in their favour); <see cref="Available"/> what can still go on the account (their credit left plus the
/// money in their favour); <see cref="DueSince"/> when the oldest unpaid charge fell due, when the account is overdue.
/// </summary>
public sealed record POSCustomerAccount(Guid CustomerId, decimal CreditLimit, decimal Balance, decimal Available, decimal InFavour, decimal Overdue,
    DateTime? DueSince)
{
    public bool IsOverdue => DueSince is not null;

    /// <summary>What they owe (0 when nothing, or when money is in their favour).</summary>
    public decimal Owes => Math.Max(0m, Balance);

    /// <summary>
    /// The "On account" button reads "From account" when the money in the customer's favour pays all of <paramref name="due"/> (no credit is used).
    /// </summary>
    public bool PaysFromFavour(decimal due) => due > 0m && InFavour >= due;
}

/// <summary>
/// MISS-12b: a payment received at the till towards a customer's account (the amount, how it was paid), or why it was refused (nothing was
/// saved). <see cref="HardwareNotices"/>: what the printer or the drawer could not do (the payment stands).
/// </summary>
public sealed record POSAccountPaymentResult(bool IsSuccess, Guid PaymentId, decimal Amount, decimal BalanceAfter, string? ErrorCode, string? ErrorMessage,
    IReadOnlyList<POSHardwareNotice>? HardwareNotices = null)
{
    /// <summary>The number printed on the payment receipt ("P-1A2B3C4D").</summary>
    public string ReceiptNumber => "P-" + PaymentId.ToString("N")[..8].ToUpperInvariant();

    public static POSAccountPaymentResult Success(Guid paymentId, decimal amount, decimal balanceAfter, IReadOnlyList<POSHardwareNotice>? hardwareNotices = null)
        => new(true, paymentId, amount, balanceAfter, null, null, hardwareNotices);

    public static POSAccountPaymentResult Failure(string errorCode, string errorMessage) => new(false, Guid.Empty, 0m, 0m, errorCode, errorMessage);
}
