using CustomerAccounts.Application.Commands;
using CustomerAccounts.Application.Queries;
using CustomerAccounts.Contracts.Interfaces;
using CustomerAccounts.Contracts.Models;
using CustomerAccounts.Domain.Entities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Core.Results;

namespace CustomerAccounts.Infrastructure.Services;

/// <summary>Implements ICustomerAccountReader from CustomerAccounts.Contracts (read-only, for operations the calling module already authorized).</summary>
internal sealed class CustomerAccountReader(
    GetCustomerAccountQueryHandler account, ListCustomerAccountsQueryHandler list, GetAccountStatementQueryHandler statement,
    GetReturnAccountPartQueryHandler returnPart, GetAccountMoneyQueryHandler money) : ICustomerAccountReader
{
    public Task<CustomerAccountResult> GetAccountAsync(Guid customerId, CancellationToken cancellationToken = default)
        => account.ExecuteAsync(new GetCustomerAccountQuery(customerId), cancellationToken);

    public Task<IReadOnlyList<CustomerAccountResult>> GetAccountsAsync(IReadOnlyCollection<Guid>? customerIds = null, CancellationToken cancellationToken = default)
        => list.ExecuteAsync(new ListCustomerAccountsQuery(customerIds), cancellationToken);

    public async Task<AccountStatementResult> GetStatementAsync(Guid customerId, DateTime from, DateTime to, CancellationToken cancellationToken = default)
    {
        var result = await statement.ExecuteAsync(new GetAccountStatementQuery(customerId, from, to), cancellationToken);
        return result.IsSuccess ? result.Value : new AccountStatementResult(customerId, from, to, 0m, [], 0m);
    }

    public Task<decimal> GetReturnAccountPartAsync(Guid customerId, Guid saleId, decimal refundAmount, CancellationToken cancellationToken = default)
        => returnPart.ExecuteAsync(customerId, saleId, refundAmount, cancellationToken);

    public Task<AccountMoneyTotals> GetMoneyBetweenAsync(DateTime from, DateTime to, CancellationToken cancellationToken = default)
        => money.ExecuteAsync(from, to, cancellationToken);
}

/// <summary>
/// Implements ICustomerAccountLedger from CustomerAccounts.Contracts by wrapping the ledger operations. An UNEXPECTED failure (database locked
/// or unavailable, disk error) reaches the calling module as a failed result with a plain sentence, never as an exception or database text;
/// the details go to the log (as the cash drawer, FIX-06).
/// </summary>
internal sealed class CustomerAccountLedger(CustomerAccountLedgerOperations operations, ILogger<CustomerAccountLedger>? logger = null) : ICustomerAccountLedger
{
    public Task<AccountEntryOutcome> ChargeSaleAsync(ChargeSaleToAccountRequest request, CancellationToken cancellationToken = default)
        => RunAsync(request.CustomerId, ct => operations.ChargeSaleAsync(request, ct), cancellationToken);

    public Task<AccountEntryOutcome> ReceivePaymentAsync(AccountMoneyRequest request, CancellationToken cancellationToken = default)
        => RunAsync(request.CustomerId, ct => operations.ReceivePaymentAsync(request, ct), cancellationToken);

    public Task<AccountEntryOutcome> RecordReturnAsync(AccountReturnRequest request, CancellationToken cancellationToken = default)
        => RunAsync(request.CustomerId, ct => operations.RecordReturnAsync(request, ct), cancellationToken);

    public Task<AccountEntryOutcome> PayOutAsync(AccountMoneyRequest request, CancellationToken cancellationToken = default)
        => RunAsync(request.CustomerId, ct => operations.PayOutAsync(request, ct), cancellationToken);

    private async Task<AccountEntryOutcome> RunAsync(Guid customerId,
        Func<CancellationToken, Task<Result<(AccountEntry? Entry, decimal BalanceAfter)>>> operation, CancellationToken cancellationToken)
    {
        Result<(AccountEntry? Entry, decimal BalanceAfter)> result;
        try
        {
            result = await operation(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            (logger ?? NullLogger<CustomerAccountLedger>.Instance).LogError(ex, "Changing the account of customer {CustomerId} failed unexpectedly.", customerId);
            return AccountEntryOutcome.Failure("CustomerAccounts.OperationFailed",
                "The customer's account could not be changed and nothing was recorded on it. Try again; if it keeps failing, contact support.");
        }

        if (result.IsFailure) return AccountEntryOutcome.Failure(result.Error.Code, result.Error.Description);
        var (entry, balance) = result.Value;
        return AccountEntryOutcome.Success(entry?.Id.Value, entry is null ? 0m : Math.Abs(entry.Amount), balance);
    }
}

/// <summary>MISS-12d: implements IAccountStatementSlips (the till asks after its own permission check; an unexpected failure is a plain sentence).</summary>
internal sealed class AccountStatementSlips(CustomerAccounts.Application.Printing.PrintStatementSlipCommandHandler print, ILogger<AccountStatementSlips>? logger = null) : IAccountStatementSlips
{
    public async Task<(bool IsSuccess, string? ErrorMessage)> PrintShortAsync(Guid customerId, CancellationToken cancellationToken = default)
    {
        try
        {
            var printed = await print.ExecuteAsync(new CustomerAccounts.Application.Printing.PrintStatementSlipCommand(customerId), cancellationToken);
            return printed.IsSuccess ? (true, null) : (false, printed.Error.Description);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            (logger ?? (ILogger)NullLogger.Instance).LogError(ex, "The short statement of customer {CustomerId} could not be printed.", customerId);
            return (false, "The statement could not be printed. Try again; if it keeps failing, contact support.");
        }
    }
}
