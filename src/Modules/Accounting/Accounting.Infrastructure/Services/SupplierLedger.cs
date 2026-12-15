using Accounting.Application.Commands;
using Accounting.Contracts.Interfaces;
using Accounting.Contracts.Models;

namespace Accounting.Infrastructure.Services;

/// <summary>MISS-13c: the suppliers' accounts for Purchasing's operations (see <see cref="ISupplierLedger"/>): trusted calls, no permission check.</summary>
internal sealed class SupplierLedger(SupplierLedgerOperations operations) : ISupplierLedger
{
    public async Task<SupplierLedgerOutcome> RecordGoodsReceivedAsync(SupplierGoodsRequest request, CancellationToken cancellationToken = default)
    {
        var done = await operations.ReceivedAsync(request, cancellationToken);
        return done.IsSuccess ? SupplierLedgerOutcome.Success(done.Value) : SupplierLedgerOutcome.Failure(done.Error.Code, done.Error.Description);
    }

    public async Task<SupplierLedgerOutcome> RecordGoodsReturnedAsync(SupplierGoodsRequest request, CancellationToken cancellationToken = default)
    {
        var done = await operations.ReturnedAsync(request, cancellationToken);
        return done.IsSuccess ? SupplierLedgerOutcome.Success(done.Value) : SupplierLedgerOutcome.Failure(done.Error.Code, done.Error.Description);
    }
}
