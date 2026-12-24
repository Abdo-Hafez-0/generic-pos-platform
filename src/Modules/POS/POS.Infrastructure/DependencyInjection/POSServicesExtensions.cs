using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using POS.Application.Devices;
using Platform.Core.Modules;
using Platform.Infrastructure.Persistence;
using POS.Application.Abstractions;
using POS.Application.Commands;
using POS.Application.Queries;
using POS.Application.Repositories;
using POS.Contracts.Interfaces;
using POS.Infrastructure.Module;
using POS.Infrastructure.Persistence;
using POS.Infrastructure.Repositories;
using POS.Infrastructure.Services;

namespace POS.Infrastructure.DependencyInjection;

/// <summary>
/// DI registration extension for POS module services.
///
/// Called by POSHostingModule.RegisterServices(). All POS DI registration stays inside POS.Infrastructure.
///
/// POS consumes Catalog (IProductLookup, IProductBarcodeResolver), Inventory (IStockAvailabilityChecker,
/// IStockIssueService) and Sales (ISalesService) ONLY through their Contracts. Those implementations are
/// registered by the respective modules' own hosting modules, which must be registered before POS.
/// </summary>
public static class POSServicesExtensions
{
    public static IServiceCollection AddPOSModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var dbOptions = new DatabaseOptions();
        configuration.GetSection(DatabaseOptions.SectionName).Bind(dbOptions);
        var connectionString = dbOptions.BuildConnectionString();

        services.AddAtomicOperations().AddDbContext<POSDbContext>((sp, options) =>
        {
            options.UseSharedSqlite(sp, connectionString, sqliteOptions =>
            {
                sqliteOptions.MigrationsAssembly(typeof(POSDbContext).Assembly.FullName);
            });

#if DEBUG
            options.EnableSensitiveDataLogging();
            options.EnableDetailedErrors();
#endif
        });

        services.AddScoped<IPosUnitOfWork, PosUnitOfWork>();
        services.AddScoped<IPosSessionRepository, EfPosSessionRepository>();
        services.AddScoped<IPosCartRepository, EfPosCartRepository>();

        services.AddScoped<IPOSService, POSService>();
        services.AddScoped<IPOSReader, POSReader>();

        // Optional peripherals: the hardware abstractions (IReceiptPrinter, ICashDrawer, ILabelPrinter, IScale, IBarcodeScanner) are
        // resolved only if a hardware module registered them; without them every device operation reports "not configured".
        var receiptOptions = new PosReceiptOptions();
        configuration.GetSection(PosReceiptOptions.SectionName).Bind(receiptOptions);
        services.AddSingleton(receiptOptions);
        // FIX-04: the drawer that receives this till's cash sales (CashManagement is optional; its contracts are resolved only if installed).
        var cashOptions = new PosCashOptions();
        configuration.GetSection(PosCashOptions.SectionName).Bind(cashOptions);
        services.AddSingleton(cashOptions);
        // FIX-08c: the most a cashier may give
        var discountOptions = new PosDiscountOptions();
        configuration.GetSection(PosDiscountOptions.SectionName).Bind(discountOptions);
        services.AddSingleton(discountOptions);
        // MISS-10: the time limit for returns
        var returnOptions = new PosReturnOptions();
        configuration.GetSection(PosReturnOptions.SectionName).Bind(returnOptions);
        services.AddSingleton(returnOptions);
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IPOSDevices, POSDevices>();
        services.AddSingleton<IPOSBarcodeInput, POSBarcodeInput>();

        services.AddSingleton<IModule, POSModule>();
        services.AddHostedService<POSDatabaseInitializer>();
        services.AddModuleMigrator<POSDbContext>("pos");   // PKG-02: a new version changes the data under the updater's protection

        services.AddSingleton<Platform.Application.Abstractions.Authorization.ICapabilityProvider, POS.Application.Security.POSCapabilityProvider>();
        services.AddTransient<OpenPosSessionCommandHandler>();
        services.AddTransient<ClosePosSessionCommandHandler>();
        services.AddTransient<StartCartCommandHandler>();
        services.AddTransient<AddProductToCartCommandHandler>();
        services.AddTransient<RemoveProductFromCartCommandHandler>();
        services.AddTransient<ChangeCartQuantityCommandHandler>();
        services.AddTransient<ClearCartCommandHandler>();
        services.AddTransient<CheckoutCartCommandHandler>();
        services.AddTransient<RefundSaleCommandHandler>();   // MISS-10
        services.AddTransient<ReturnableSaleQueryHandler>();   // MISS-10b
        services.AddTransient<ReceiveAccountPaymentCommandHandler>();   // MISS-12b
        services.AddTransient<GetTillCustomerAccountQueryHandler>();   // MISS-12b
        services.AddTransient<PayOutAccountCommandHandler>();   // MISS-12c
        services.AddTransient<PrintAccountStatementCommandHandler>();   // MISS-12d
        // MISS-12c: the till is the cash desk of the Customer accounts screen (the accounts module never depends on the till)
        services.AddScoped<CustomerAccounts.Contracts.Interfaces.IAccountCashDesk, AccountCashDesk>();
        // MISS-13b: and of the accounting module (cash for expenses out of this computer's drawer shift)
        services.AddScoped<Accounting.Contracts.Interfaces.IAccountingCashDesk, AccountingCashDesk>();
        services.AddTransient<SetLineDiscountCommandHandler>();   // FIX-08c
        services.AddTransient<SetCartDiscountCommandHandler>();   // FIX-08c
        services.AddTransient<FindSaleCustomersQueryHandler>();   // FIX-11
        services.AddTransient<SetSaleCustomerCommandHandler>();   // FIX-11

        services.AddTransient<GetPosSessionQueryHandler>();
        services.AddTransient<GetCartQueryHandler>();
        services.AddTransient<GetCurrentCartQueryHandler>();
        services.AddTransient<GetOpenSessionForCashierQueryHandler>();
        services.AddTransient<GetSaleWarehousesQueryHandler>();
        services.AddTransient<SuggestProductsQueryHandler>();   // MISS-14a
        services.AddTransient<GetFrequentSellersQueryHandler>();   // MISS-14b
        services.AddTransient<GetRunningLowNoticeQueryHandler>();   // MISS-14c
        services.AddTransient<GetShiftReportQueryHandler>();   // MISS-17
        services.AddTransient<POS.Application.Printing.PrintShiftReportCommandHandler>();   // MISS-17b
        services.AddScoped<CashManagement.Contracts.Interfaces.IShiftReports, ShiftReports>();   // MISS-17: the till's figures for the Cash drawer screen

        services.AddTransient<PrintReceiptCommandHandler>();
        services.AddTransient<GetRecentReceiptsQueryHandler>();   // MISS-07c
        services.AddTransient<OpenCashDrawerCommandHandler>();
        // MISS-07b: the Devices screen (the platform's IDeviceSetup is optional: without it the handlers say so plainly)
        services.AddTransient<GetDeviceSetupQueryHandler>();
        services.AddTransient<CheckDevicesCommandHandler>();
        services.AddTransient<TestDeviceCommandHandler>();
        services.AddTransient<SaveDeviceSettingsCommandHandler>();
        services.AddTransient<PrintProductLabelCommandHandler>();
        services.AddTransient<PrintProductLabelsCommandHandler>();   // MISS-15
        services.AddScoped<Catalog.Contracts.Interfaces.IProductLabels, ProductLabels>();   // MISS-15: the till prints labels for Products and Purchasing
        services.AddTransient<ReadWeightQueryHandler>();
        services.AddTransient<GetDeviceStatusQueryHandler>();

        return services;
    }
}
