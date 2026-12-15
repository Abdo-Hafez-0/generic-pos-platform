using Accounting.Application.Repositories;
using Accounting.Domain.Entities;
using Accounting.Domain.Enums;
using Accounting.Domain.ValueObjects;
using Accounting.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Accounting.Infrastructure.Repositories;

/// <summary>Amounts are TEXT (exact decimals): the account keeps its balance, and nothing here adds amounts in SQL.</summary>
internal sealed class EfSupplierAccountRepository(AccountingDbContext dbContext) : ISupplierAccountRepository
{
    public Task<SupplierAccount?> GetBySupplierAsync(Guid supplierId, CancellationToken cancellationToken = default)
        => dbContext.SupplierAccounts.FirstOrDefaultAsync(a => a.SupplierId == supplierId, cancellationToken);

    public async Task AddAsync(SupplierAccount account, CancellationToken cancellationToken = default)
        => await dbContext.SupplierAccounts.AddAsync(account, cancellationToken);

    public Task<bool> HasEntryAsync(SupplierAccountId accountId, SupplierEntryKind kind, string referenceType, Guid referenceId, CancellationToken cancellationToken = default)
        => dbContext.SupplierEntries.AnyAsync(e => e.AccountId == accountId && e.Kind == kind && e.ReferenceType == referenceType && e.ReferenceId == referenceId, cancellationToken);

    public async Task<IReadOnlyList<SupplierAccount>> ListAsync(IReadOnlyCollection<Guid>? supplierIds, CancellationToken cancellationToken = default)
    {
        var query = dbContext.SupplierAccounts.AsNoTracking();
        if (supplierIds is not null)
        {
            var ids = supplierIds.Distinct().ToList();
            query = query.Where(a => ids.Contains(a.SupplierId));
        }

        return await query.ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SupplierEntry>> GetEntriesAsync(SupplierAccountId accountId, DateTime from, DateTime to, CancellationToken cancellationToken = default)
        => await dbContext.SupplierEntries.AsNoTracking()
            .Where(e => e.AccountId == accountId && e.RecordedAt >= from && e.RecordedAt < to)
            .OrderBy(e => e.Number)
            .ToListAsync(cancellationToken);

    public async Task<decimal> GetBalanceBeforeAsync(SupplierAccountId accountId, DateTime at, CancellationToken cancellationToken = default)
    {
        var last = await dbContext.SupplierEntries.AsNoTracking()
            .Where(e => e.AccountId == accountId && e.RecordedAt < at)
            .OrderByDescending(e => e.Number)
            .FirstOrDefaultAsync(cancellationToken);
        return last?.BalanceAfter ?? 0m;
    }

    public async Task<IReadOnlyList<(Guid SupplierId, SupplierEntry Entry)>> GetPaymentsAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
    {
        var rows = await (from e in dbContext.SupplierEntries.AsNoTracking()
                          join a in dbContext.SupplierAccounts.AsNoTracking() on e.AccountId equals a.Id
                          where e.Kind == SupplierEntryKind.Payment && e.RecordedAt >= fromUtc && e.RecordedAt < toUtc
                          orderby e.RecordedAt
                          select new { a.SupplierId, Entry = e }).ToListAsync(cancellationToken);
        return rows.Select(r => (r.SupplierId, r.Entry)).ToList();
    }
}
