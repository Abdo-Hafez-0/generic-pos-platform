using CustomerAccounts.Infrastructure.Module;
using CustomerAccounts.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Platform.Core.Modules;
using Platform.Infrastructure.Persistence;

namespace CustomerAccounts.Infrastructure.DependencyInjection;

/// <summary>DI registration for the CustomerAccounts module (called by CustomerAccountsHostingModule).</summary>
public static class CustomerAccountsServicesExtensions
{
    public static IServiceCollection AddCustomerAccountsModule(this IServiceCollection services, IConfiguration configuration)
    {
        // The same physical SQLite file as every other module DbContext.
        var dbOptions = new DatabaseOptions();
        configuration.GetSection(DatabaseOptions.SectionName).Bind(dbOptions);
        var connectionString = dbOptions.BuildConnectionString();

        services.AddAtomicOperations().AddDbContext<CustomerAccountsDbContext>((sp, options) =>
        {
            options.UseSharedSqlite(sp, connectionString, sqliteOptions =>
            {
                sqliteOptions.MigrationsAssembly(typeof(CustomerAccountsDbContext).Assembly.FullName);
            });

#if DEBUG
            options.EnableSensitiveDataLogging();
            options.EnableDetailedErrors();
#endif
        });

        services.AddCustomerAccountsCore();
        // MISS-12d: the shop's name and receipt lines on the printed statement (the till's "PosReceipt" settings)
        var printOptions = new CustomerAccounts.Application.Printing.StatementPrintOptions();
        configuration.GetSection(CustomerAccounts.Application.Printing.StatementPrintOptions.SectionName).Bind(printOptions);
        services.AddSingleton(printOptions);

        services.AddSingleton<IModule, CustomerAccountsModule>();
        services.AddHostedService<CustomerAccountsDatabaseInitializer>();
        services.AddModuleMigrator<CustomerAccountsDbContext>("customer-accounts");   // PKG-02: a new version changes the data under the updater's protection
        return services;
    }

    /// <summary>The module's services without the DbContext/hosting plumbing (also used by tests with an in-memory database).</summary>
    public static IServiceCollection AddCustomerAccountsCore(this IServiceCollection services)
    {
        services.AddScoped<CustomerAccounts.Application.Abstractions.ICustomerAccountsUnitOfWork, CustomerAccountsUnitOfWork>();
        services.AddScoped<CustomerAccounts.Application.Repositories.ICustomerAccountRepository, CustomerAccounts.Infrastructure.Repositories.EfCustomerAccountRepository>();
        services.AddScoped<CustomerAccounts.Contracts.Interfaces.ICustomerAccountReader, CustomerAccounts.Infrastructure.Services.CustomerAccountReader>();
        services.AddScoped<CustomerAccounts.Contracts.Interfaces.ICustomerAccountLedger, CustomerAccounts.Infrastructure.Services.CustomerAccountLedger>();
        services.AddSingleton<Platform.Application.Abstractions.Authorization.ICapabilityProvider, CustomerAccounts.Application.Security.CustomerAccountsCapabilityProvider>();
        services.AddTransient<CustomerAccounts.Application.Queries.GetCustomerAccountQueryHandler>();
        services.AddTransient<CustomerAccounts.Application.Queries.ListCustomerAccountsQueryHandler>();
        services.AddTransient<CustomerAccounts.Application.Queries.GetAccountStatementQueryHandler>();
        services.AddTransient<CustomerAccounts.Application.Queries.GetReturnAccountPartQueryHandler>();
        services.AddTransient<CustomerAccounts.Application.Queries.GetAccountMoneyQueryHandler>();   // MISS-12c
        services.AddTransient<CustomerAccounts.Application.Queries.ListAccountRowsQueryHandler>();   // MISS-12c
        services.AddTransient<CustomerAccounts.Application.Printing.PrintStatementSlipCommandHandler>();   // MISS-12d
        services.AddScoped<CustomerAccounts.Contracts.Interfaces.IAccountStatementSlips, CustomerAccounts.Infrastructure.Services.AccountStatementSlips>();
        services.AddTransient<CustomerAccounts.Application.Commands.SetCreditTermsCommandHandler>();
        services.AddTransient<CustomerAccounts.Application.Commands.SetOpeningBalanceCommandHandler>();
        services.AddTransient<CustomerAccounts.Application.Commands.CustomerAccountLedgerOperations>();
        return services;
    }
}
