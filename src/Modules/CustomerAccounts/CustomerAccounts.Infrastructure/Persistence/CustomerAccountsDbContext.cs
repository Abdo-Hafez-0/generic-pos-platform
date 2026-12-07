using CustomerAccounts.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CustomerAccounts.Infrastructure.Persistence;

/// <summary>
/// The CustomerAccounts module's DbContext. Owns ONLY the cacc_* tables; shares the physical SQLite file with the other module DbContexts but
/// never defines, reads or writes another module's tables. No cross-module foreign keys. Migration assembly: CustomerAccounts.Infrastructure.
/// </summary>
public sealed class CustomerAccountsDbContext : DbContext
{
    public CustomerAccountsDbContext(DbContextOptions<CustomerAccountsDbContext> options) : base(options)
    {
    }

    public DbSet<CustomerAccount> Accounts { get; set; } = null!;
    public DbSet<AccountEntry> Entries { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CustomerAccountsDbContext).Assembly);
    }
}
