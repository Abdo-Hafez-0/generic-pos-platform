using System.Globalization;
using Accounting.Contracts.Interfaces;
using Accounting.Contracts.Models;
using CashManagement.Contracts.Interfaces;
using CashManagement.Contracts.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Application.Abstractions.Authorization;
using Platform.Application.Abstractions.Hardware;
using POS.Application.Devices;

namespace POS.Infrastructure.Services;

/// <summary>
/// MISS-13b: the till's cash desk for the accounting module (Accounting.Contracts IAccountingCashDesk, implemented here so accounting never
/// depends on the till): cash for an expense leaves THIS computer's drawer shift (PosCash:DrawerCode) as a Pay out with the expense as its
/// reason; a cancelled expense's cash goes back as a Pay in. Runs inside the caller's transaction; the caller has authorized the user.
/// </summary>
internal sealed class AccountingCashDesk(
    ICashMovementRecorder? cashRecorder = null,
    ICashSessionReader? cashShifts = null,
    PosCashOptions? cashOptions = null,
    PosReceiptOptions? receiptOptions = null,
    ICashDrawer? cashDrawer = null,
    ICurrentUser? currentUser = null,
    ILogger<AccountingCashDesk>? logger = null,
    IAuthorizationService? authorization = null) : IAccountingCashDesk
{
    private readonly ILogger _logger = logger ?? NullLogger<AccountingCashDesk>.Instance;

    private string Drawer => (cashOptions ?? new PosCashOptions()).DrawerCode;

    public Task<bool> CanUseCashAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(cashRecorder is not null && cashShifts is not null);

    public Task<AccountingCashResult> TakeCashAsync(AccountingCashRequest request, CancellationToken cancellationToken = default)
        => MoveAsync(request, CashMovementKindContract.PayOut, cancellationToken);

    public Task<AccountingCashResult> ReturnCashAsync(AccountingCashRequest request, CancellationToken cancellationToken = default)
        => MoveAsync(request, CashMovementKindContract.PayIn, cancellationToken);

    public async Task<string?> OpenDrawerAsync(CancellationToken cancellationToken = default)
    {
        if (cashDrawer is null || !(receiptOptions ?? new PosReceiptOptions()).AutoOpenDrawerOnCashSale) return null;
        try
        {
            var opened = await cashDrawer.OpenAsync(cancellationToken);
            // a computer without a drawer device is not a problem (as after a cash sale)
            return opened.IsSuccess || HardwareErrors.IsNotConfigured(opened.Error)
                ? null
                : $"The cash drawer could not be opened ({opened.Error.Description}); the money was recorded.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The cash drawer could not be opened after an accounting cash movement.");
            return "The cash drawer could not be opened; the money was recorded.";
        }
    }

    private async Task<AccountingCashResult> MoveAsync(AccountingCashRequest request, CashMovementKindContract kind, CancellationToken cancellationToken)
    {
        if (cashRecorder is null || cashShifts is null)
            return AccountingCashResult.Failure("POS.AccountingCash.Unavailable", "No cash drawer is kept on this computer.");
        if (request.Amount <= 0m)
            return AccountingCashResult.Failure("POS.AccountingCash.AmountInvalid", "The amount must be greater than zero.");

        var drawer = Drawer;
        var shift = await cashShifts.GetOpenSessionAsync(drawer, cancellationToken);
        if (shift is null)
            return AccountingCashResult.Failure("POS.AccountingCash.DrawerNotOpen",
                $"The cash drawer '{drawer}' has no open shift. Open it on the Cash drawer screen, or choose bank transfer or other.");
        if (kind == CashMovementKindContract.PayOut && shift.Balance < request.Amount)
            return AccountingCashResult.Failure("POS.AccountingCash.NotEnoughCash",
                await POS.Application.Commands.DrawerCash.TooLittleAsync(authorization, shift.Balance, Money(request.Amount), cancellationToken));

        var by = currentUser is { IsAuthenticated: true } me ? me.UserName : null;
        var moved = await cashRecorder.RecordMovementAsync(new RecordCashMovementRequest(shift.SessionId, kind, request.Amount,
            Reason: request.Reason, ReferenceType: request.ReferenceType, ReferenceId: request.ReferenceId, RecordedBy: by), cancellationToken);
        return moved.IsSuccess
            ? AccountingCashResult.Success(shift.DrawerCode)
            : AccountingCashResult.Failure(moved.ErrorCode ?? "POS.AccountingCash.Failed", $"The cash could not be recorded in the drawer: {moved.ErrorMessage}");
    }

    private static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);
}
