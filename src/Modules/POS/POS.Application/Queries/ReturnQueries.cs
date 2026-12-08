using CustomerAccounts.Contracts.Interfaces;
using Platform.Application.Abstractions.Authorization;
using Platform.Core.Results;
using POS.Application.Devices;
using POS.Contracts.Models;
using Sales.Contracts.Interfaces;
using Sales.Contracts.Models;

namespace POS.Application.Queries;

/// <summary>MISS-10b: a completed sale for the till's return, by its id (Sales history's "Return").</summary>
public sealed record GetReturnableSaleQuery(Guid SaleId);

/// <summary>MISS-10b: a completed sale for the till's return, by the receipt number printed on it ("S-1A2B3C4D").</summary>
public sealed record FindReturnableSaleQuery(string ReceiptNumber);

/// <summary>
/// MISS-10b: reads a completed sale through Sales.Contracts for the till's return - its lines, what is left to return, and whether it is past
/// the shop's limit (PosReturns:DaysAllowed). Reading needs no permission (like Sales history); giving the refund does (RefundSaleCommandHandler).
/// </summary>
public sealed class ReturnableSaleQueryHandler(ISalesReader salesReader, PosReturnOptions? returnOptions = null, TimeProvider? timeProvider = null,
    ICustomerAccountReader? accounts = null)
{
    public async Task<POSReturnableSale?> HandleAsync(GetReturnableSaleQuery query, CancellationToken cancellationToken = default)
    {
        var sale = await salesReader.GetReturnableAsync(query.SaleId, cancellationToken);
        var mapped = Map(sale);
        if (mapped is null || sale?.CustomerId is not { } customerId) return mapped;

        // MISS-12b: the sale was made to a customer - what of a refund goes to their account first, and "Keep on account" (accounts module only)
        if (accounts is null) return mapped with { CustomerId = customerId };
        return mapped with
        {
            CustomerId = customerId,
            AccountPart = await accounts.GetReturnAccountPartAsync(customerId, sale.SaleId, sale.GrandTotal, cancellationToken),
            CanKeepOnAccount = true,
        };
    }

    public async Task<POSFindReturnResult> HandleAsync(FindReturnableSaleQuery query, CancellationToken cancellationToken = default)
    {
        var number = query.ReceiptNumber?.Trim() ?? string.Empty;
        var found = number.Length == 0 ? [] : await salesReader.FindCompletedByReceiptNumberAsync(number, cancellationToken);
        switch (found.Count)
        {
            case 0:
                return POSFindReturnResult.Failure("POS.Return.ReceiptNotFound", $"No completed sale has the receipt number '{number}'.");
            case > 1:
                return POSFindReturnResult.Failure("POS.Return.ReceiptAmbiguous",
                    $"The receipt number '{number}' matches {found.Count} sales. Open the sale from Sales history instead.");
        }

        var sale = await HandleAsync(new GetReturnableSaleQuery(found[0]), cancellationToken);
        return sale is null
            ? POSFindReturnResult.Failure("POS.Return.ReceiptNotFound", $"No completed sale has the receipt number '{number}'.")
            : POSFindReturnResult.Success(sale);
    }

    /// <summary>The number printed on the sale's receipt (as the receipt handlers print it).</summary>
    public static string ReceiptNumberOf(Guid saleId) => "S-" + saleId.ToString("N")[..8].ToUpperInvariant();

    private POSReturnableSale? Map(ReturnableSaleResult? sale)
    {
        if (sale is null) return null;

        var days = Math.Max(0, (returnOptions ?? new PosReturnOptions()).DaysAllowed);
        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        return new POSReturnableSale(sale.SaleId, ReceiptNumberOf(sale.SaleId), sale.CompletedAtUtc, sale.CustomerName, sale.GrandTotal, sale.RefundedTotal,
            sale.Lines.Select(l => new POSReturnableLine(l.SaleItemId, l.ProductSku, l.ProductName, l.SoldQuantity, l.ReturnedQuantity, l.LineTotal, l.RefundedAmount)).ToList(),
            IsLate: now - sale.CompletedAtUtc > TimeSpan.FromDays(days), DaysAllowed: days);
    }
}

/// <summary>MISS-12b: the attached customer's account for the till's line (owner's choice: what they owe, the limit, what is overdue).</summary>
public sealed record GetTillCustomerAccountQuery(Guid CustomerId);

/// <summary>
/// MISS-12b: reads a customer's account through CustomerAccounts.Contracts for the till. Anyone who may sell sees the balance of the customer
/// attached to their sale (they need it to sell on account); null without the customer accounts module.
/// </summary>
public sealed class GetTillCustomerAccountQueryHandler(IAuthorizationService authorization, ICustomerAccountReader? accounts = null)
{
    public async Task<Result<POSCustomerAccount?>> HandleAsync(GetTillCustomerAccountQuery query, CancellationToken cancellationToken = default)
    {
        var allowed = await authorization.AuthorizeAsync(POS.Application.Security.POSCapabilities.CreateSale, cancellationToken);
        if (allowed.IsFailure) return Result.Failure<POSCustomerAccount?>(allowed.Error);
        if (accounts is null || query.CustomerId == Guid.Empty) return Result.Success<POSCustomerAccount?>(null);

        var account = await accounts.GetAccountAsync(query.CustomerId, cancellationToken);
        return Result.Success<POSCustomerAccount?>(new POSCustomerAccount(account.CustomerId, account.CreditLimit, account.Balance, account.Available,
            account.InFavour, account.Overdue, account.DueSince));
    }
}
