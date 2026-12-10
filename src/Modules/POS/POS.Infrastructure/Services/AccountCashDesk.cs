using CustomerAccounts.Contracts.Interfaces;
using CustomerAccounts.Contracts.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Application.Abstractions.Authorization;
using Platform.Core.Results;
using POS.Application.Commands;
using POS.Contracts.Models;

namespace POS.Infrastructure.Services;

/// <summary>
/// MISS-12c: the till's cash desk for the Customer accounts screen (CustomerAccounts.Contracts IAccountCashDesk, implemented here so the
/// accounts module never depends on the till): payments and deposits through <see cref="ReceiveAccountPaymentCommandHandler"/>, money paid
/// out through <see cref="PayOutAccountCommandHandler"/> - the same operations, permission, drawer and receipts as at the till. A bank
/// transfer is the till's "Other" method named "Bank transfer". An unexpected failure is a plain sentence (the details go to the log).
/// </summary>
internal sealed class AccountCashDesk(
    ReceiveAccountPaymentCommandHandler receive,
    PayOutAccountCommandHandler payOut,
    IAuthorizationService authorization,
    ILogger<AccountCashDesk>? logger = null) : IAccountCashDesk
{
    public const string BankTransfer = "Bank transfer";

    private readonly ILogger _logger = logger ?? NullLogger<AccountCashDesk>.Instance;

    public Task<bool> CanUseAsync(CancellationToken cancellationToken = default)
        => authorization.IsAllowedAsync(POS.Application.Security.POSCapabilities.CreateSale, cancellationToken);

    public Task<AccountCashDeskResult> ReceiveAsync(Guid customerId, decimal amount, AccountMoneyMethodContract method, string? note = null,
        CancellationToken cancellationToken = default)
        => GuardAsync("receive", async () =>
        {
            var (till, detail) = Method(method);
            return Map(await receive.HandleAsync(new ReceiveAccountPaymentCommand(customerId, amount, till, detail, note), cancellationToken));
        });

    public Task<AccountCashDeskResult> PayOutAsync(Guid customerId, decimal amount, AccountMoneyMethodContract method, string? note = null,
        CancellationToken cancellationToken = default)
        => GuardAsync("pay out", async () =>
        {
            var (till, detail) = Method(method);
            return Map(await payOut.HandleAsync(new PayOutAccountCommand(customerId, amount, till, detail, note), cancellationToken));
        });

    private static (POSPaymentMethod Method, string? Detail) Method(AccountMoneyMethodContract method) => method switch
    {
        AccountMoneyMethodContract.Cash => (POSPaymentMethod.Cash, null),
        AccountMoneyMethodContract.Card => (POSPaymentMethod.Card, null),
        _ => (POSPaymentMethod.Other, BankTransfer),
    };

    private static AccountCashDeskResult Map(Result<AccountPaymentOutcome> result)
        => result.IsSuccess
            ? AccountCashDeskResult.Success("P-" + result.Value.PaymentId.ToString("N")[..8].ToUpperInvariant(), result.Value.BalanceAfter,
                result.Value.HardwareNotices.Count > 0 ? string.Join(" ", result.Value.HardwareNotices.Select(n => n.Message)) : null)
            : AccountCashDeskResult.Failure(result.Error.Code, result.Error.Description);

    private async Task<AccountCashDeskResult> GuardAsync(string what, Func<Task<AccountCashDeskResult>> work)
    {
        try
        {
            return await work();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "The account cash desk could not {What}; the transaction was rolled back.", what);
            return AccountCashDeskResult.Failure("POS.AccountCashDesk.NotSaved", "The money could not be recorded and nothing was changed. Try again; if it keeps failing, contact support.");
        }
    }
}
