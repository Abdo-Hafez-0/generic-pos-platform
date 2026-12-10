using System.Globalization;
using CustomerAccounts.Application.Abstractions;
using CustomerAccounts.Application.Queries;
using CustomerAccounts.Application.Repositories;
using CustomerAccounts.Application.Security;
using CustomerAccounts.Contracts.Interfaces;
using CustomerAccounts.Contracts.Models;
using CustomerAccounts.Domain.Entities;
using Customers.Contracts.Interfaces;
using Platform.Application.Abstractions.Auditing;
using Platform.Application.Abstractions.Authorization;
using Platform.Application.Abstractions.Hardware;
using Platform.Core.Results;

namespace CustomerAccounts.Application.Printing;

/// <summary>The shop's name and the receipt's header and footer lines (the "PosReceipt" settings the till prints with).</summary>
public sealed class StatementPrintOptions
{
    public const string SectionName = "PosReceipt";

    public string? StoreName { get; set; }
    public string[] HeaderLines { get; set; } = [];
    public string[] FooterLines { get; set; } = [];
}

/// <summary>
/// MISS-12d (owner's decisions 2026-12-10): the short statement on the receipt printer - the customer, when it was printed, the balance
/// before, the last <see cref="Entries"/> entries (oldest first), the balance now, what is overdue and the limit - in the language the
/// app is showing (the current UI culture). Amounts and dates in the receipt's own plain forms (0.00, dd/MM). Pure: no I/O.
/// </summary>
public static class StatementSlip
{
    public const int Entries = 10;

    public static ReceiptSlip Build(string customer, CustomerAccountResult account, IReadOnlyList<AccountStatementLine> recent, decimal balanceBefore,
        DateTimeOffset printedAt, TimeZoneInfo shopZone)
    {
        var lines = new List<ReceiptSlipLine>
        {
            new(StatementText.Customer, customer),
            new(StatementText.Printed, TimeZoneInfo.ConvertTime(printedAt, shopZone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)),
            new(string.Empty, Rule: true),
        };

        if (recent.Count == 0)
            lines.Add(new(StatementText.NoEntries));
        else
        {
            lines.Add(new(StatementText.BalanceBefore, Signed(balanceBefore)));
            foreach (var entry in recent)
                lines.Add(new($"{Day(entry.At, shopZone)} {What(entry)}", Signed(entry.Amount)));
        }

        lines.Add(new(string.Empty, Rule: true));
        lines.Add(account.Balance switch
        {
            > 0m => new(StatementText.BalanceOwed, Money(account.Balance), Bold: true),
            < 0m => new(StatementText.InYourFavour, Money(-account.Balance), Bold: true),
            _ => new(StatementText.Balance, Money(0m), Bold: true),
        });
        if (account is { IsOverdue: true, DueSince: { } since })
            lines.Add(new(string.Format(CultureInfo.CurrentCulture, StatementText.OverdueSince, Day(since, shopZone)), Money(account.Overdue)));
        lines.Add(new(account.CreditLimit > 0m
            ? string.Format(CultureInfo.CurrentCulture, StatementText.LimitLine, Money(account.CreditLimit), Money(account.Available))
            : StatementText.NoCredit));
        return new ReceiptSlip(StatementText.Title, lines);
    }

    /// <summary>"Sale S-1A2B3C4D", "Payment P-...", "Return R-...", "Paid out P-...", "Opening balance".</summary>
    public static string What(AccountStatementLine entry)
    {
        var number = entry.ReferenceId is { } id ? id.ToString("N")[..8].ToUpperInvariant() : string.Empty;
        return entry.Kind switch
        {
            AccountEntryKindContract.Opening => StatementText.Opening,
            AccountEntryKindContract.Sale => $"{StatementText.Sale} S-{number}",
            AccountEntryKindContract.Payment => $"{StatementText.Payment} P-{number}",
            AccountEntryKindContract.Return => $"{StatementText.Return} R-{number}",
            _ => $"{StatementText.PaidOut} P-{number}",
        };
    }

    private static string Day(DateTime utc, TimeZoneInfo zone)
        => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone).ToString("dd/MM", CultureInfo.InvariantCulture);

    private static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Signed(decimal value) => value < 0m ? "-" + Money(-value) : Money(value);
}

/// <summary>MISS-12d: prints a customer's short statement on the receipt printer.</summary>
public sealed record PrintStatementSlipCommand(Guid CustomerId);

/// <summary>
/// MISS-12d: the short statement on the receipt printer. From the Customer accounts screen it needs accounts.account.view; the till asks
/// through CustomerAccounts.Contracts (IAccountStatementSlips) for the customer attached to its sale, after its own check. Audited.
/// </summary>
public sealed class PrintStatementSlipCommandHandler(
    ICustomerAccountRepository accounts,
    GetCustomerAccountQueryHandler account,
    IAuthorizationService authorization,
    ICustomerLookup? customers = null,
    IReceiptPrinter? printer = null,
    StatementPrintOptions? options = null,
    ICurrentUser? currentUser = null,
    IBusinessEventSink? businessEvents = null,
    TimeProvider? timeProvider = null)
{
    public async Task<Result> HandleAsync(PrintStatementSlipCommand command, CancellationToken cancellationToken = default)
    {
        var allowed = await authorization.AuthorizeAsync(CustomerAccountsCapabilities.ViewAccounts, cancellationToken);
        return allowed.IsFailure ? allowed : await ExecuteAsync(command, cancellationToken);
    }

    /// <summary>The same WITHOUT the capability check, for the till (through the contract, after its own check).</summary>
    internal async Task<Result> ExecuteAsync(PrintStatementSlipCommand command, CancellationToken cancellationToken = default)
    {
        if (printer is null)
            return Result.Failure(Error.Conflict("CustomerAccounts.Statement.NoPrinter", "No receipt printer is set up on this computer."));
        var customer = customers is null ? null : await customers.FindByIdAsync(command.CustomerId, cancellationToken);
        if (customer is null)
            return Result.Failure(Error.NotFound("CustomerAccounts.Statement.CustomerNotFound", "That customer was not found."));

        var current = await account.ExecuteAsync(new GetCustomerAccountQuery(command.CustomerId), cancellationToken);
        var held = await accounts.GetByCustomerAsync(command.CustomerId, cancellationToken);
        IReadOnlyList<AccountStatementLine> recent = held is null ? [] : (await accounts.GetLastEntriesAsync(held.Id, StatementSlip.Entries, cancellationToken)).Select(e => e.ToLine()).ToList();
        var before = recent.Count == 0 ? 0m : recent[0].BalanceAfter - recent[0].Amount;

        var clock = timeProvider ?? TimeProvider.System;
        var settings = options ?? new StatementPrintOptions();
        var name = $"{customer.Code} {customer.Name}";
        var slip = StatementSlip.Build(name, current, recent, before, clock.GetUtcNow(), clock.LocalTimeZone);
        var document = new ReceiptDocument(settings.StoreName, settings.HeaderLines ?? [], "ST-" + command.CustomerId.ToString("N")[..8].ToUpperInvariant(),
            TimeZoneInfo.ConvertTime(clock.GetUtcNow(), clock.LocalTimeZone), currentUser is { IsAuthenticated: true } me ? me.UserName : null,
            [], current.Balance, null, settings.FooterLines ?? [], Slip: slip);

        Result printed;
        try
        {
            printed = await HardwareGuard.RunAsync("receipt printer", () => printer.PrintAsync(document, CancellationToken.None));
        }
        catch (Exception ex)
        {
            printed = HardwareErrors.Failed("receipt printer", ex.Message);
        }

        await businessEvents.TryRecordAsync(BusinessEvent.Create(CustomerAccountsCapabilities.Module, "accounts.statement-printed", "customer-account", command.CustomerId.ToString(),
            printed.IsSuccess ? $"The short statement of {name} was printed (balance {current.Balance.ToString("0.00", CultureInfo.InvariantCulture)})."
                : $"The short statement of {name} could not be printed: {printed.Error.Description}"));
        return printed.IsSuccess ? printed
            : Result.Failure(Error.Failure("CustomerAccounts.Statement.PrintFailed", $"The statement could not be printed: {printed.Error.Description}"));
    }
}
