using CustomerAccounts.Application.Abstractions;

namespace CustomerAccounts.Infrastructure.Persistence;

internal sealed class CustomerAccountsUnitOfWork(CustomerAccountsDbContext dbContext) : ICustomerAccountsUnitOfWork
{
    public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        => dbContext.SaveChangesAsync(cancellationToken);
}
