using Accounting.Application.Abstractions;
using Accounting.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Accounting.Infrastructure.Persistence;

/// <summary>
/// The Accounting module's DbContext. Owns ONLY the acct_* tables; shares the physical SQLite file with the other module DbContexts but never
/// defines, reads or writes another module's tables. No cross-module foreign keys. Migration assembly: Accounting.Infrastructure.
/// </summary>
public sealed class AccountingDbContext : DbContext
{
    public AccountingDbContext(DbContextOptions<AccountingDbContext> options) : base(options)
    {
    }

    public DbSet<ExpenseCategory> ExpenseCategories { get; set; } = null!;
    public DbSet<Expense> Expenses { get; set; } = null!;
    public DbSet<SupplierAccount> SupplierAccounts { get; set; } = null!;   // MISS-13c
    public DbSet<SupplierEntry> SupplierEntries { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AccountingDbContext).Assembly);
    }
}

internal sealed class AccountingUnitOfWork(AccountingDbContext dbContext) : IAccountingUnitOfWork
{
    public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        => dbContext.SaveChangesAsync(cancellationToken);
}
