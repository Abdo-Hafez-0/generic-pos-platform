using Accounting.Infrastructure.Module;
using Accounting.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Platform.Core.Modules;
using Platform.Infrastructure.Persistence;

namespace Accounting.Infrastructure.DependencyInjection;

/// <summary>DI registration for the Accounting module (called by AccountingHostingModule).</summary>
public static class AccountingServicesExtensions
{
    public static IServiceCollection AddAccountingModule(this IServiceCollection services, IConfiguration configuration)
    {
        // The same physical SQLite file as every other module DbContext.
        var dbOptions = new DatabaseOptions();
        configuration.GetSection(DatabaseOptions.SectionName).Bind(dbOptions);
        var connectionString = dbOptions.BuildConnectionString();

        services.AddAtomicOperations().AddDbContext<AccountingDbContext>((sp, options) =>
        {
            options.UseSharedSqlite(sp, connectionString, sqliteOptions =>
            {
                sqliteOptions.MigrationsAssembly(typeof(AccountingDbContext).Assembly.FullName);
            });

#if DEBUG
            options.EnableSensitiveDataLogging();
            options.EnableDetailedErrors();
#endif
        });

        services.AddAccountingCore();
        services.AddSingleton<IModule, AccountingModule>();
        services.AddHostedService<AccountingDatabaseInitializer>();
        services.AddModuleMigrator<AccountingDbContext>("accounting");   // PKG-02: a new version changes the data under the updater's protection
        return services;
    }

    /// <summary>The module's services without the DbContext/hosting plumbing (also used by tests with an in-memory database).</summary>
    public static IServiceCollection AddAccountingCore(this IServiceCollection services)
    {
        services.AddScoped<Accounting.Application.Abstractions.IAccountingUnitOfWork, AccountingUnitOfWork>();
        services.AddScoped<Accounting.Application.Repositories.IExpenseRepository, Accounting.Infrastructure.Repositories.EfExpenseRepository>();
        services.AddScoped<Accounting.Contracts.Interfaces.IExpenseReader, Accounting.Infrastructure.Services.ExpenseReader>();
        services.AddSingleton<Platform.Application.Abstractions.Authorization.ICapabilityProvider, Accounting.Application.Security.AccountingCapabilityProvider>();
        services.AddTransient<Accounting.Application.Queries.ListExpenseCategoriesQueryHandler>();
        services.AddTransient<Accounting.Application.Queries.ListExpensesQueryHandler>();
        services.AddTransient<Accounting.Application.Commands.AddStartingCategoriesCommandHandler>();
        services.AddTransient<Accounting.Application.Commands.ExpenseCategoryCommandsHandler>();
        services.AddTransient<Accounting.Application.Commands.ExpenseCommandsHandler>();
        // MISS-13c: supplier accounts
        services.AddScoped<Accounting.Application.Repositories.ISupplierAccountRepository, Accounting.Infrastructure.Repositories.EfSupplierAccountRepository>();
        services.AddScoped<Accounting.Contracts.Interfaces.ISupplierLedger, Accounting.Infrastructure.Services.SupplierLedger>();
        services.AddTransient<Accounting.Application.Commands.SupplierLedgerOperations>();
        services.AddTransient<Accounting.Application.Commands.SupplierAccountCommandsHandler>();
        services.AddTransient<Accounting.Application.Queries.ListSupplierAccountRowsQueryHandler>();
        services.AddTransient<Accounting.Application.Queries.GetSupplierStatementQueryHandler>();
        // MISS-13d: profit and the accountant's workbook
        services.AddTransient<Accounting.Application.Queries.ProfitCalculator>();
        services.AddTransient<Accounting.Application.Queries.GetProfitQueryHandler>();
        services.AddTransient<Accounting.Application.Commands.ExportAccountsWorkbookCommandHandler>();
        services.AddScoped<Accounting.Contracts.Interfaces.IProfitReader, Accounting.Infrastructure.Services.ProfitReader>();
        return services;
    }
}
