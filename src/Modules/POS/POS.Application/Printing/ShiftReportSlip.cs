using System.Globalization;
using CashManagement.Contracts.Models;
using Platform.Application.Abstractions.Auditing;
using Platform.Application.Abstractions.Authorization;
using Platform.Application.Abstractions.Hardware;
using Platform.Core.Results;
using POS.Application.Devices;
using POS.Application.Queries;
using POS.Application.Security;

namespace POS.Application.Printing;

/// <summary>
/// MISS-17b (owner's decisions 2026-12-22): a shift's figures as the lines of the end-of-day report, in the language the app is showing.
/// The Cash drawer screen shows these lines and the receipt printer prints them, so screen and paper never differ. A line that would only say
/// nothing (no discounts, no refunds, no pay-ins ...) is left out. Amounts and dates in the receipt's own plain forms. Pure: no I/O.
/// </summary>
public static class ShiftReportSlip
{
    public static ShiftReportPage Build(ShiftReportResult report, TimeZoneInfo shopZone)
    {
        var lines = new List<ShiftReportLine>();
        void Line(string left, string right = "", bool bold = false) => lines.Add(new(left, right, bold));
        void Amount(string left, decimal value) { if (value != 0m) Line(left, Money(value)); }
        void Section(string title) { lines.Add(new(string.Empty, Rule: true)); Line(title, bold: true); }

        if (!report.IsClosed) Line(ShiftReportText.NotClosed, bold: true);
        Line(ShiftReportText.Drawer, report.DrawerCode);
        Line(ShiftReportText.Opened, Time(report.OpenedAtUtc, shopZone));
        Line(ShiftReportText.OpenedBy, report.OpenedBy);
        if (report.ClosedAtUtc is { } closed)
        {
            Line(ShiftReportText.Closed, Time(closed, shopZone));
            if (!string.IsNullOrWhiteSpace(report.ClosedBy)) Line(ShiftReportText.ClosedBy, report.ClosedBy);
        }
        else Line(ShiftReportText.AsOf, Time(report.AsOfUtc, shopZone));

        if (report.HasSales)
        {
            Section(ShiftReportText.SalesHeading);
            Line(Counted(ShiftReportText.Sales, report.SaleCount), Money(report.SalesBeforeDiscounts));
            Amount(ShiftReportText.Discounts, -report.Discounts);
            if (report.RefundCount > 0) Line(Counted(ShiftReportText.Refunds, report.RefundCount), Money(-report.Refunds));
            Line(ShiftReportText.NetSales, Money(report.NetSales), bold: true);
            Line(ShiftReportText.TaxIncluded, Money(report.NetTax));
        }

        if (report.Methods.Count > 0)
        {
            Section(ShiftReportText.PaidHeading);
            foreach (var method in report.Methods)
            {
                Amount(Method(method), method.Received);
                Amount($"{Method(method)} - {ShiftReportText.GivenBack}", -method.GivenBack);
            }
        }

        if (report.AccountMoney.Count > 0)
        {
            Section(ShiftReportText.AccountsHeading);
            foreach (var method in report.AccountMoney)
            {
                Amount(Method(method), method.Received);
                Amount($"{Method(method)} - {ShiftReportText.GivenBack}", -method.GivenBack);
            }
        }

        if (report.Cashiers.Count > 0)
        {
            Section(ShiftReportText.CashiersHeading);
            foreach (var cashier in report.Cashiers)
                Line(Counted(cashier.Cashier ?? ShiftReportText.NotAtTill, cashier.SaleCount), Money(cashier.Total));
        }

        if (report.TopProducts.Count > 0)
        {
            Section(ShiftReportText.ProductsHeading);
            foreach (var product in report.TopProducts)
                Line($"{product.Quantity.ToString("0.###", CultureInfo.InvariantCulture)} x {product.Name}", Money(product.Total));
        }

        if (report.PayInsAndOuts.Count > 0)
        {
            // the reason on a line of its own: it may be long, and the paper cuts what does not fit beside an amount
            Section(ShiftReportText.PayInsHeading);
            foreach (var move in report.PayInsAndOuts)
            {
                Line($"{Time(move.RecordedAtUtc, shopZone, "dd/MM HH:mm")} {move.RecordedBy}".TrimEnd(), Money(move.IsPayIn ? move.Amount : -move.Amount));
                if (!string.IsNullOrWhiteSpace(move.Reason)) Line(move.Reason.Trim());
            }
        }

        var cash = report.Cash;
        Section(ShiftReportText.CashHeading);
        Line(ShiftReportText.OpeningFloat, Money(cash.OpeningFloat));
        Amount(ShiftReportText.CashSales, cash.Sales);
        Amount(ShiftReportText.CashRefunds, -cash.Refunds);
        Amount(ShiftReportText.AccountPayments, cash.AccountPayments);
        Amount(ShiftReportText.AccountPayouts, -cash.AccountPayouts);
        Amount(ShiftReportText.PayIns, cash.PayIns);
        Amount(ShiftReportText.PayOuts, -cash.PayOuts);
        Line(ShiftReportText.Expected, Money(cash.Expected), bold: true);
        if (cash.Counted is { } counted) Line(ShiftReportText.Counted, Money(counted), bold: true);
        if (cash.Difference is { } difference) Line(ShiftReportText.Difference, Money(difference), bold: true);

        if (!report.Outside.IsEmpty)
        {
            Section(ShiftReportText.OutsideHeading);
            if (report.Outside.SaleCount > 0) Line(Counted(ShiftReportText.Sales, report.Outside.SaleCount), Money(report.Outside.Sales));
            if (report.Outside.RefundCount > 0) Line(Counted(ShiftReportText.Refunds, report.Outside.RefundCount), Money(-report.Outside.Refunds));
        }

        if (!string.IsNullOrWhiteSpace(report.Notes))
        {
            Section(ShiftReportText.Notes);
            Line(report.Notes.Trim());
        }

        return new ShiftReportPage(report.IsClosed ? ShiftReportText.Title : ShiftReportText.TitleSoFar, lines);
    }

    private static string Method(ShiftMethodTotal method) => method.Method switch
    {
        "Cash" => ShiftReportText.Cash,
        "Card" => ShiftReportText.Card,
        "Account" => ShiftReportText.OnAccount,
        _ => method.Detail ?? ShiftReportText.Other,
    };

    private static string Counted(string what, int count) => $"{what} ({count.ToString(CultureInfo.InvariantCulture)})";

    private static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Time(DateTime utc, TimeZoneInfo zone, string format = "yyyy-MM-dd HH:mm")
        => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone).ToString(format, CultureInfo.InvariantCulture);
}

/// <summary>MISS-17b: prints the report of a shift on the receipt printer.</summary>
public sealed record PrintShiftReportCommand(Guid SessionId);

/// <summary>
/// MISS-17b: the end-of-day report on the receipt printer - by itself when a shift is closed, again from the recent shifts, or "so far" while
/// it is open. Whoever may read the report may print it (<see cref="GetShiftReportQueryHandler"/>). A printer problem is only reported: the
/// shift stays closed. Audited.
/// </summary>
public sealed class PrintShiftReportCommandHandler(
    GetShiftReportQueryHandler reports,
    IAuthorizationService authorization,
    IReceiptPrinter? printer = null,
    PosReceiptOptions? options = null,
    ICurrentUser? currentUser = null,
    IBusinessEventSink? businessEvents = null,
    TimeProvider? timeProvider = null)
{
    private const string Device = "receipt printer";

    /// <summary>A receipt printer is set up on this computer. One that does not even tell its state is: printing then says what is wrong.</summary>
    public async Task<bool> HasPrinterAsync(CancellationToken cancellationToken = default)
    {
        if (printer is null) return false;
        var status = await HardwareGuard.RunAsync(Device, async () => Result.Success(await printer.GetStatusAsync(cancellationToken)));
        return status.IsFailure || status.Value.State != DeviceState.NotConfigured;
    }

    public async Task<Result> HandleAsync(PrintShiftReportCommand command, CancellationToken cancellationToken = default)
    {
        var allowed = await authorization.AuthorizeAsync(GetShiftReportQueryHandler.ManageShifts, cancellationToken);
        if (allowed.IsFailure) return allowed;
        if (printer is null) return Result.Failure(HardwareErrors.NotConfigured(Device));

        var report = await reports.HandleAsync(new GetShiftReportQuery(command.SessionId), cancellationToken);
        if (report.IsFailure) return Result.Failure(report.Error);

        var clock = timeProvider ?? TimeProvider.System;
        var settings = options ?? new PosReceiptOptions();
        var page = ShiftReportSlip.Build(report.Value, clock.LocalTimeZone);
        var slip = new ReceiptSlip(page.Title, page.Lines.Select(l => new ReceiptSlipLine(l.Left, l.Right, l.Bold, l.Rule)).ToList());
        var document = new ReceiptDocument(settings.StoreName, settings.HeaderLines ?? [], "Z-" + command.SessionId.ToString("N")[..8].ToUpperInvariant(),
            TimeZoneInfo.ConvertTime(clock.GetUtcNow(), clock.LocalTimeZone), currentUser is { IsAuthenticated: true } me ? me.UserName : null,
            [], report.Value.NetSales, null, [], Slip: slip);   // no footer: "thank you" is for customers

        var printed = await HardwareGuard.RunAsync(Device, () => printer.PrintAsync(document, CancellationToken.None));
        var what = $"The report of drawer {report.Value.DrawerCode}'s shift{(report.Value.IsClosed ? string.Empty : " so far")}";
        await businessEvents.TryRecordAsync(BusinessEvent.Create(POSCapabilities.Module, "pos.shift-report.printed", "cash-session", command.SessionId.ToString(),
            printed.IsSuccess ? $"{what} was printed." : $"{what} could not be printed: {printed.Error.Description}"));
        return printed;
    }
}
