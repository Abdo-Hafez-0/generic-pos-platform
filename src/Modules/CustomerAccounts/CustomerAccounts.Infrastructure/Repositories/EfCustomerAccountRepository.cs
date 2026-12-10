using CustomerAccounts.Application.Repositories;
using CustomerAccounts.Domain.Entities;
using CustomerAccounts.Domain.Enums;
using CustomerAccounts.Domain.ValueObjects;
using CustomerAccounts.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CustomerAccounts.Infrastructure.Repositories;

/// <summary>
/// Amounts are stored as TEXT (exact decimals), so nothing here adds or compares amounts in SQL: the account keeps its balance, and the few
/// entries a calculation needs (an account's charges, a sale's entries) are read and added up in memory.
/// </summary>
internal sealed class EfCustomerAccountRepository(CustomerAccountsDbContext dbContext) : ICustomerAccountRepository
{
    private static readonly AccountEntryKind[] ChargeKinds = [AccountEntryKind.Opening, AccountEntryKind.Sale, AccountEntryKind.PaidOut];

    public Task<CustomerAccount?> GetByCustomerAsync(Guid customerId, CancellationToken cancellationToken = default)
        => dbContext.Accounts.FirstOrDefaultAsync(a => a.CustomerId == customerId, cancellationToken);

    public async Task AddAsync(CustomerAccount account, CancellationToken cancellationToken = default)
        => await dbContext.Accounts.AddAsync(account, cancellationToken);

    public Task<bool> HasEntryAsync(CustomerAccountId accountId, AccountEntryKind kind, string referenceType, Guid referenceId, CancellationToken cancellationToken = default)
        => dbContext.Entries.AnyAsync(e => e.AccountId == accountId && e.Kind == kind && e.ReferenceType == referenceType && e.ReferenceId == referenceId, cancellationToken);

    public async Task<IReadOnlyList<AccountEntry>> GetChargesAsync(CustomerAccountId accountId, CancellationToken cancellationToken = default)
    {
        var entries = await dbContext.Entries.AsNoTracking()
            .Where(e => e.AccountId == accountId && ChargeKinds.Contains(e.Kind))
            .OrderBy(e => e.Number)
            .ToListAsync(cancellationToken);
        return entries.Where(e => e.Amount > 0m).ToList();
    }

    public async Task<IReadOnlyDictionary<CustomerAccountId, IReadOnlyList<AccountEntry>>> GetChargesAsync(
        IReadOnlyCollection<CustomerAccountId> accountIds, CancellationToken cancellationToken = default)
    {
        var ids = accountIds.Distinct().ToList();
        var entries = await dbContext.Entries.AsNoTracking()
            .Where(e => ids.Contains(e.AccountId) && ChargeKinds.Contains(e.Kind))
            .ToListAsync(cancellationToken);
        return entries.Where(e => e.Amount > 0m)
            .GroupBy(e => e.AccountId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<AccountEntry>)g.OrderBy(e => e.Number).ToList());
    }

    public async Task<(decimal Charged, decimal Returned)> GetSaleOnAccountAsync(CustomerAccountId accountId, Guid saleId, CancellationToken cancellationToken = default)
    {
        var entries = await dbContext.Entries.AsNoTracking()
            .Where(e => e.AccountId == accountId
                && ((e.Kind == AccountEntryKind.Sale && e.ReferenceType == "sale" && e.ReferenceId == saleId)
                    || (e.Kind == AccountEntryKind.Return && e.SaleId == saleId)))
            .ToListAsync(cancellationToken);
        return (entries.Where(e => e.Kind == AccountEntryKind.Sale).Sum(e => e.Amount),
                entries.Where(e => e.Kind == AccountEntryKind.Return).Sum(e => -e.Amount));
    }

    public async Task<IReadOnlyList<AccountEntry>> GetEntriesAsync(CustomerAccountId accountId, DateTime from, DateTime to, CancellationToken cancellationToken = default)
        => await dbContext.Entries.AsNoTracking()
            .Where(e => e.AccountId == accountId && e.RecordedAt >= from && e.RecordedAt < to)
            .OrderBy(e => e.Number)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<AccountEntry>> GetLastEntriesAsync(CustomerAccountId accountId, int count, CancellationToken cancellationToken = default)
        => (await dbContext.Entries.AsNoTracking()
                .Where(e => e.AccountId == accountId)
                .OrderByDescending(e => e.Number)
                .Take(Math.Max(1, count))
                .ToListAsync(cancellationToken))
            .OrderBy(e => e.Number).ToList();

    public async Task<IReadOnlyList<AccountEntry>> GetEntriesOfKindsAsync(IReadOnlyCollection<AccountEntryKind> kinds, DateTime from, DateTime to,
        CancellationToken cancellationToken = default)
        => await dbContext.Entries.AsNoTracking()
            .Where(e => kinds.Contains(e.Kind) && e.RecordedAt >= from && e.RecordedAt <= to)
            .ToListAsync(cancellationToken);

    public async Task<decimal> GetBalanceBeforeAsync(CustomerAccountId accountId, DateTime at, CancellationToken cancellationToken = default)
    {
        var last = await dbContext.Entries.AsNoTracking()
            .Where(e => e.AccountId == accountId && e.RecordedAt < at)
            .OrderByDescending(e => e.Number)
            .FirstOrDefaultAsync(cancellationToken);
        return last?.BalanceAfter ?? 0m;
    }

    public async Task<IReadOnlyList<CustomerAccount>> ListAsync(IReadOnlyCollection<Guid>? customerIds, CancellationToken cancellationToken = default)
    {
        var query = dbContext.Accounts.AsNoTracking();
        if (customerIds is not null)
        {
            var ids = customerIds.Distinct().ToList();
            query = query.Where(a => ids.Contains(a.CustomerId));
        }

        return await query.ToListAsync(cancellationToken);
    }
}
