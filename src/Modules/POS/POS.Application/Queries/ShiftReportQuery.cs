using CashManagement.Contracts;
using CashManagement.Contracts.Interfaces;
using CashManagement.Contracts.Models;
using Payments.Contracts.Interfaces;
using Payments.Contracts.Models;
using Platform.Application.Abstractions.Authorization;
using Platform.Core.Results;
using POS.Application.Commands;
using POS.Application.Devices;
using POS.Application.Repositories;
using Sales.Contracts.Interfaces;
using Sales.Contracts.Models;

namespace POS.Application.Queries;

/// <summary>MISS-17: the figures of a cash drawer shift, open or closed.</summary>
public sealed record GetShiftReportQuery(Guid SessionId);

/// <summary>
/// MISS-17a (owner 2026-12-22): puts a shift's figures together from the drawer, Sales and Payments (their contracts only) - sales and
/// refunds by the time they were made, money by way of paying, discounts, tax, cashiers, top products, pay-ins and pay-outs, the cash.
/// Money for customer accounts is kept apart from money taken for sales. One installation is one till: the shift of the till's own drawer
/// (PosCash:DrawerCode) carries the sales; another drawer's report has only its cash. A closed shift needs the permission to open and close
/// shifts; an open one needs the permission to see the expected cash.
/// </summary>
public sealed class GetShiftReportQueryHandler(
    ISalesReader sales,
    IPosCartRepository carts,
    IAuthorizationService authorization,
    ICashSessionReader? shifts = null,
    IPaymentReader? payments = null,
    PosCashOptions? cashOptions = null)
{
    public const int TopProductCount = 5;
    internal const string ManageShifts = "cash.session.manage";

    public async Task<Result<ShiftReportResult>> HandleAsync(GetShiftReportQuery query, CancellationToken cancellationToken = default)
    {
        var shift = shifts is null ? null : await shifts.GetShiftAsync(query.SessionId, cancellationToken);
        var allowed = await authorization.AuthorizeAsync(shift is { ClosedAtUtc: null } ? CashCapabilities.ViewExpected : ManageShifts, cancellationToken);
        if (allowed.IsFailure) return Result.Failure<ShiftReportResult>(allowed.Error);
        if (shift is null) return Result.Failure<ShiftReportResult>(Error.NotFound("POS.ShiftReport.ShiftNotFound", "That shift was not found."));

        var from = shift.OpenedAtUtc;
        var to = shift.ClosedAtUtc ?? DateTime.UtcNow;   // sales and shifts are stamped with the computer's clock
        var isTill = string.Equals(shift.DrawerCode, (cashOptions ?? new PosCashOptions()).DrawerCode.Trim(), StringComparison.OrdinalIgnoreCase);

        IReadOnlyList<CompletedSaleDetailResult> sold = isTill ? await sales.GetCompletedDetailsBetweenAsync(from, to, cancellationToken) : [];
        IReadOnlyList<RefundGivenResult> refunds = isTill ? await sales.GetRefundsBetweenAsync(from, to, cancellationToken) : [];

        return Result.Success(new ShiftReportResult(
            shift.SessionId, shift.DrawerCode, shift.OpenedBy, from, shift.ClosedAtUtc, shift.ClosedBy, shift.Notes, to, isTill,
            sold.Count, sold.Sum(s => s.GrandTotal + s.Discount), sold.Sum(s => s.Discount), sold.Sum(s => s.GrandTotal), sold.Sum(s => s.TaxTotal),
            refunds.Count, refunds.Sum(r => r.Amount), refunds.Sum(r => r.TaxIncluded),
            await MethodsAsync(sold, refunds, cancellationToken),
            isTill ? await AccountMoneyAsync(from, to, cancellationToken) : [],
            await CashiersAsync(sold, cancellationToken),
            TopProducts(sold),
            shift.Movements.Where(m => m.Kind is CashMovementKindContract.PayIn or CashMovementKindContract.PayOut)
                .Select(m => new ShiftPayInOut(m.Kind == CashMovementKindContract.PayIn, m.Amount, m.Reason, m.RecordedBy, m.RecordedAtUtc)).ToList(),
            Cash(shift),
            isTill && shift.PreviousClosedAtUtc is { } previous ? await OutsideAsync(previous, from, cancellationToken) : new ShiftOutside(0, 0m, 0, 0m)));
    }

    /// <summary>How the shift's sales were paid and its refunds given back - looked up by sale and return, so it always matches the totals.</summary>
    private async Task<IReadOnlyList<ShiftMethodTotal>> MethodsAsync(IReadOnlyList<CompletedSaleDetailResult> sold, IReadOnlyList<RefundGivenResult> refunds,
        CancellationToken cancellationToken)
    {
        if (payments is null) return [];
        var paid = await payments.GetPaymentsForReferencesAsync("sale", sold.Select(s => s.SaleId).ToList(), cancellationToken);
        var back = await payments.GetPaymentsForReferencesAsync("return", refunds.Select(r => r.ReturnId).ToList(), cancellationToken);
        return ByMethod(paid.Concat(back));
    }

    /// <summary>Money customers paid towards their accounts, and money in their favour given back.</summary>
    private async Task<IReadOnlyList<ShiftMethodTotal>> AccountMoneyAsync(DateTime from, DateTime to, CancellationToken cancellationToken)
        => payments is null ? [] : ByMethod(await payments.GetPaymentsBetweenAsync(
            [ReceiveAccountPaymentCommandHandler.ReferenceType, PayOutAccountCommandHandler.ReferenceType], from, to, cancellationToken));

    private static List<ShiftMethodTotal> ByMethod(IEnumerable<PaymentResult> payments)
        => payments.Where(p => p.Status == PaymentStatusContract.Recorded)
            .GroupBy(p => (p.Method, Detail: p.Method == PaymentMethodContract.Other ? p.MethodDetail?.Trim().ToUpperInvariant() : null))
            .OrderBy(g => g.Key.Method).ThenBy(g => g.Key.Detail, StringComparer.Ordinal)
            .Select(g => new ShiftMethodTotal(g.Key.Method.ToString(), g.Key.Detail is null ? null : g.First().MethodDetail!.Trim(),
                g.Where(p => !p.IsRefund).Sum(p => p.Amount), g.Where(p => p.IsRefund).Sum(p => p.Amount)))
            .ToList();

    private async Task<IReadOnlyList<ShiftCashierTotal>> CashiersAsync(IReadOnlyList<CompletedSaleDetailResult> sold, CancellationToken cancellationToken)
    {
        if (sold.Count == 0) return [];
        var cashiers = await carts.GetCashiersBySaleAsync(sold.Select(s => s.SaleId).ToList(), cancellationToken);
        return sold.GroupBy(s => cashiers.GetValueOrDefault(s.SaleId))
            .Select(g => new ShiftCashierTotal(g.Key, g.Count(), g.Sum(s => s.GrandTotal)))
            .OrderByDescending(c => c.Total).ThenBy(c => c.Cashier, StringComparer.Ordinal).ToList();
    }

    private static List<ShiftProductTotal> TopProducts(IReadOnlyList<CompletedSaleDetailResult> sold)
        => sold.SelectMany(s => s.Lines).GroupBy(l => l.CatalogProductId)
            .Select(g => new ShiftProductTotal(g.Key, g.Last().ProductName, g.Sum(l => l.Quantity), g.Sum(l => l.LineTotal)))
            .OrderByDescending(p => p.Quantity).ThenByDescending(p => p.Total).ThenBy(p => p.Name, StringComparer.Ordinal)
            .Take(TopProductCount).ToList();

    private static ShiftCash Cash(CashShiftResult shift)
    {
        decimal Sum(CashMovementKindContract kind) => shift.Movements.Where(m => m.Kind == kind).Sum(m => m.Amount);
        return new ShiftCash(shift.OpeningFloat, Sum(CashMovementKindContract.CashSale), Sum(CashMovementKindContract.CashRefund),
            Sum(CashMovementKindContract.AccountPayment), Sum(CashMovementKindContract.AccountPayout),
            Sum(CashMovementKindContract.PayIn), Sum(CashMovementKindContract.PayOut), shift.Expected, shift.Counted, shift.Variance);
    }

    /// <summary>What was sold or given back after the previous shift closed and before this one opened (by card: cash needs an open shift).</summary>
    private async Task<ShiftOutside> OutsideAsync(DateTime previousClosed, DateTime opened, CancellationToken cancellationToken)
    {
        var sold = (await sales.GetCompletedBetweenAsync(previousClosed, opened, cancellationToken)).Where(s => s.CompletedAt > previousClosed && s.CompletedAt < opened).ToList();
        var back = (await sales.GetRefundsBetweenAsync(previousClosed, opened, cancellationToken)).Where(r => r.ProcessedAtUtc > previousClosed && r.ProcessedAtUtc < opened).ToList();
        return new ShiftOutside(sold.Count, sold.Sum(s => s.GrandTotal), back.Count, back.Sum(r => r.Amount));
    }
}
