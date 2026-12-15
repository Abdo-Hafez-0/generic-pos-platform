using System.Reflection;

namespace Architecture.Tests;

/// <summary>
/// Provides a central registry of all assemblies that belong to the platform
/// and client layers. This registry is expanded as new assemblies are added.
///
/// NOTE: Client.Desktop targets net10.0-windows and cannot be directly referenced
/// by the Architecture.Tests project (which targets net10.0). Client.Desktop boundary
/// rules are enforced by build-time inspection of its .csproj references rather than
/// by NetArchTest. This is documented in the ClientLayerTests class.
/// </summary>
internal static class Assemblies
{
    // -----------------------------------------------------------------------
    // Platform assemblies (Stage 1)
    // -----------------------------------------------------------------------

    internal static readonly Assembly PlatformCore =
        typeof(Platform.Core.Results.Result).Assembly;

    internal static readonly Assembly PlatformContracts =
        typeof(Platform.Contracts.Events.IDomainEventPublisher).Assembly;

    internal static readonly Assembly PlatformApplication =
        typeof(Platform.Application.Abstractions.Messaging.ICommand).Assembly;

    internal static readonly Assembly PlatformInfrastructure =
        typeof(Platform.Infrastructure.PlatformInfrastructureAssemblyMarker).Assembly;

    // -----------------------------------------------------------------------
    // Client assemblies (Stage 2)
    // -----------------------------------------------------------------------

    internal static readonly Assembly ClientHost =
        typeof(Client.Host.Hosting.IApplicationHost).Assembly;

    internal static readonly Assembly ClientModuleHost =
        typeof(Client.ModuleHost.ModuleHostRegistrar).Assembly;

    internal static readonly Assembly ClientLicensing =
        typeof(Client.Licensing.ClientLicensingAssemblyMarker).Assembly;

    internal static readonly Assembly ClientUpdater =
        typeof(Client.Updater.ClientUpdaterAssemblyMarker).Assembly;

    // MISS-04a: local backup of the business database
    internal static readonly Assembly ClientBackup =
        typeof(Client.Backup.ClientBackupAssemblyMarker).Assembly;

    // MISS-05: the log file, crash reports and the support file
    internal static readonly Assembly ClientDiagnostics =
        typeof(Client.Diagnostics.ClientDiagnosticsAssemblyMarker).Assembly;

    // MISS-04e: the encrypted cloud backup format, shared by the CloudBackup module and the vendor's escrow tool
    internal static readonly Assembly SecurityBackupEnvelope =
        typeof(Security.BackupEnvelope.BackupEnvelope).Assembly;

    // MISS-04f: VENDOR ONLY - the escrow private key side, and the offline tool that uses it
    internal static readonly Assembly SecurityBackupEnvelopeRecovery =
        typeof(Security.BackupEnvelope.Recovery.EscrowPrivateKey).Assembly;

    internal static readonly Assembly BackupEscrowRecoveryTool =
        typeof(Tools.BackupEscrowRecovery.EscrowRecoveryTool).Assembly;

    // Note: Client.Desktop (net10.0-windows) cannot be referenced here.
    // See ClientLayerTests for documentation of how Desktop boundaries are verified.

    // -----------------------------------------------------------------------
    // Module assemblies (Stage 5+)
    // -----------------------------------------------------------------------

    // Catalog module assemblies (Stage 5A)
    // Note: Catalog.UI is net10.0-windows and cannot be referenced here (TFM gap).
    // Its boundary rules are enforced via .csproj reference inspection.
    internal static readonly Assembly CatalogDomain =
        typeof(Catalog.Domain.Entities.Product).Assembly;

    internal static readonly Assembly CatalogContracts =
        typeof(Catalog.Contracts.Interfaces.IProductLookup).Assembly;

    internal static readonly Assembly CatalogApplication =
        typeof(Catalog.Application.Commands.CreateProductCommandHandler).Assembly;

    internal static readonly Assembly CatalogInfrastructure =
        typeof(Catalog.Infrastructure.Module.CatalogModule).Assembly;

    // -----------------------------------------------------------------------
    // Convenience groupings
    // -----------------------------------------------------------------------

    internal static IReadOnlyList<Assembly> AllPlatformAssemblies =>
    [
        PlatformCore,
        PlatformContracts,
        PlatformApplication,
        PlatformInfrastructure
    ];

    internal static IReadOnlyList<Assembly> AllClientAssemblies =>
    [
        ClientHost,
        ClientModuleHost,
        ClientLicensing,
        ClientUpdater,
        ClientBackup,
        ClientDiagnostics
        // Client.Desktop excluded — see note above
    ];

    internal static IReadOnlyList<Assembly> AllCatalogAssemblies =>
    [
        CatalogDomain,
        CatalogContracts,
        CatalogApplication,
        CatalogInfrastructure
        // Catalog.UI excluded — net10.0-windows TFM gap
    ];

    // Inventory module assemblies (Stage 5B)
    // Note: Inventory.UI is net10.0-windows and cannot be referenced here (TFM gap).
    internal static readonly Assembly InventoryDomain =
        typeof(Inventory.Domain.Entities.Warehouse).Assembly;

    internal static readonly Assembly InventoryContracts =
        typeof(Inventory.Contracts.Interfaces.IInventoryReader).Assembly;

    internal static readonly Assembly InventoryApplication =
        typeof(Inventory.Application.Commands.AddStockCommandHandler).Assembly;

    internal static readonly Assembly InventoryInfrastructure =
        typeof(Inventory.Infrastructure.InventoryInfrastructureAssemblyMarker).Assembly;

    internal static IReadOnlyList<Assembly> AllInventoryAssemblies =>
    [
        InventoryDomain,
        InventoryContracts,
        InventoryApplication,
        InventoryInfrastructure
        // Inventory.UI excluded — net10.0-windows TFM gap
    ];

    // Sales module assemblies (Stage 5C)
    // Note: Sales.UI is net10.0-windows and cannot be referenced here (TFM gap).
    internal static readonly Assembly SalesDomain =
        typeof(Sales.Domain.Entities.Sale).Assembly;

    internal static readonly Assembly SalesContracts =
        typeof(Sales.Contracts.Interfaces.ISalesService).Assembly;

    internal static readonly Assembly SalesApplication =
        typeof(Sales.Application.Commands.CreateSaleCommandHandler).Assembly;

    internal static readonly Assembly SalesInfrastructure =
        typeof(Sales.Infrastructure.SalesInfrastructureAssemblyMarker).Assembly;

    internal static IReadOnlyList<Assembly> AllSalesAssemblies =>
    [
        SalesDomain,
        SalesContracts,
        SalesApplication,
        SalesInfrastructure
        // Sales.UI excluded — net10.0-windows TFM gap
    ];

    // POS module assemblies (Stage 5D)
    // Note: POS.UI is net10.0-windows and cannot be referenced here (TFM gap).
    internal static readonly Assembly POSDomain =
        typeof(POS.Domain.Entities.PosCart).Assembly;

    internal static readonly Assembly POSContracts =
        typeof(POS.Contracts.Interfaces.IPOSService).Assembly;

    internal static readonly Assembly POSApplication =
        typeof(POS.Application.Commands.CheckoutCartCommandHandler).Assembly;

    internal static readonly Assembly POSInfrastructure =
        typeof(POS.Infrastructure.POSInfrastructureAssemblyMarker).Assembly;

    internal static IReadOnlyList<Assembly> AllPOSAssemblies =>
    [
        POSDomain,
        POSContracts,
        POSApplication,
        POSInfrastructure
        // POS.UI excluded - net10.0-windows TFM gap
    ];

    // Licensing assemblies (Stage 6)
    // Note: LicenseServer.Api is an ASP.NET Core host and is not referenced here.
    internal static readonly Assembly LicensingContracts =
        typeof(Licensing.Contracts.SignedLicense).Assembly;

    internal static readonly Assembly ClientLicensingHttp =
        typeof(Client.Licensing.Http.HttpLicenseClient).Assembly;

    internal static readonly Assembly LicenseServerApplication =
        typeof(LicenseServer.Application.LicenseIssuanceService).Assembly;

    internal static readonly Assembly LicenseServerInfrastructure =
        typeof(LicenseServer.Infrastructure.EcdsaLicenseSigner).Assembly;

    internal static IReadOnlyList<Assembly> AllLicenseServerAssemblies =>
    [
        LicenseServerApplication,
        LicenseServerInfrastructure
    ];

    /// <summary>Every business module's Domain, Contracts, Application and Infrastructure assembly (all 13 modules; UI excluded - TFM gap).</summary>
    internal static IReadOnlyList<Assembly> AllBusinessModuleAssemblies => AllModuleAssemblies;

    /// <summary>
    /// All 13 modules. ARCH-SOL-002 fails when a module project exists that is missing here, so a new module cannot silently escape the
    /// type-level rules (it happened before Stage 13: several generic rules only saw the first five modules).
    /// </summary>
    internal static IReadOnlyList<Assembly> AllModuleAssemblies =>
    [
        .. AllCatalogAssemblies,
        .. AllInventoryAssemblies,
        .. AllSalesAssemblies,
        .. AllPOSAssemblies,
        .. AllCustomersAssemblies,
        .. AllSuppliersAssemblies,
        .. AllPurchasingAssemblies,
        .. AllPricingAssemblies,
        .. AllPaymentsAssemblies,
        .. AllUsersAssemblies,
        .. AllAuditAssemblies,
        .. AllCashManagementAssemblies,
        .. AllFiscalAssemblies,
        .. AllCustomerAccountsAssemblies,
        .. AllAccountingAssemblies,
        .. AllReportingAssemblies,
        .. AllCloudBackupAssemblies
    ];

    // CloudBackup module assemblies (MISS-04e2; no UI project yet)
    internal static readonly Assembly CloudBackupDomain =
        typeof(CloudBackup.Domain.OutboxEntry).Assembly;

    internal static readonly Assembly CloudBackupContracts =
        typeof(CloudBackup.Contracts.IBackupClient).Assembly;

    internal static readonly Assembly CloudBackupApplication =
        typeof(CloudBackup.Application.CloudBackupService).Assembly;

    internal static readonly Assembly CloudBackupInfrastructure =
        typeof(CloudBackup.Infrastructure.CloudBackupModule).Assembly;

    internal static IReadOnlyList<Assembly> AllCloudBackupAssemblies =>
    [
        CloudBackupDomain,
        CloudBackupContracts,
        CloudBackupApplication,
        CloudBackupInfrastructure
    ];

    // The CloudBackup module's HTTP transport (the only cloud-backup project with HttpClient, rule 7)
    internal static readonly Assembly ClientCloudBackupHttp =
        typeof(Client.CloudBackup.Http.HttpBackupClient).Assembly;

    // Update system + shared security assemblies (Stage 7)
    // Note: UpdateServer.Api is an ASP.NET Core host and is not referenced here.
    internal static readonly Assembly SecurityEs256 =
        typeof(Security.Es256.Es256Verifier).Assembly;

    internal static readonly Assembly SecurityEs256Signing =
        typeof(Security.Es256.Signing.Es256Signer).Assembly;

    internal static readonly Assembly UpdatesContracts =
        typeof(Updates.Contracts.PackageManifest).Assembly;

    internal static readonly Assembly UpdatesPackage =
        typeof(Updates.Package.PackageFormat).Assembly;

    internal static readonly Assembly ClientUpdaterHttp =
        typeof(Client.Updater.Http.HttpUpdateClient).Assembly;

    internal static readonly Assembly UpdateServerApplication =
        typeof(UpdateServer.Application.UpdateDiscoveryService).Assembly;

    internal static readonly Assembly ModulePackager =
        typeof(Tools.ModulePackager.ModulePackager).Assembly;

    internal static readonly Assembly UpdatePublisher =
        typeof(Tools.UpdatePublisher.UpdatePublisher).Assembly;

    internal static IReadOnlyList<Assembly> AllUpdateAssemblies =>
    [
        UpdatesContracts,
        UpdatesPackage,
        ClientUpdater,
        ClientUpdaterHttp,
        UpdateServerApplication,
        ModulePackager,
        UpdatePublisher
    ];

    // Customers module assemblies (Stage 8)
    // Note: Customers.UI is net10.0-windows and cannot be referenced here (TFM gap).
    internal static readonly Assembly CustomersDomain =
        typeof(Customers.Domain.Entities.Customer).Assembly;

    internal static readonly Assembly CustomersContracts =
        typeof(Customers.Contracts.Interfaces.ICustomerLookup).Assembly;

    internal static readonly Assembly CustomersApplication =
        typeof(Customers.Application.Commands.CreateCustomerCommandHandler).Assembly;

    internal static readonly Assembly CustomersInfrastructure =
        typeof(Customers.Infrastructure.CustomersInfrastructureAssemblyMarker).Assembly;

    internal static IReadOnlyList<Assembly> AllCustomersAssemblies =>
    [
        CustomersDomain,
        CustomersContracts,
        CustomersApplication,
        CustomersInfrastructure
        // Customers.UI excluded - net10.0-windows TFM gap
    ];

    // Suppliers module assemblies (Stage 8)
    // Note: Suppliers.UI is net10.0-windows and cannot be referenced here (TFM gap).
    internal static readonly Assembly SuppliersDomain =
        typeof(Suppliers.Domain.Entities.Supplier).Assembly;

    internal static readonly Assembly SuppliersContracts =
        typeof(Suppliers.Contracts.Interfaces.ISupplierLookup).Assembly;

    internal static readonly Assembly SuppliersApplication =
        typeof(Suppliers.Application.Commands.CreateSupplierCommandHandler).Assembly;

    internal static readonly Assembly SuppliersInfrastructure =
        typeof(Suppliers.Infrastructure.SuppliersInfrastructureAssemblyMarker).Assembly;

    internal static IReadOnlyList<Assembly> AllSuppliersAssemblies =>
    [
        SuppliersDomain,
        SuppliersContracts,
        SuppliersApplication,
        SuppliersInfrastructure
        // Suppliers.UI excluded - net10.0-windows TFM gap
    ];

    // Purchasing module assemblies (Stage 8)
    // Note: Purchasing.UI is net10.0-windows and cannot be referenced here (TFM gap).
    internal static readonly Assembly PurchasingDomain =
        typeof(Purchasing.Domain.Entities.PurchaseOrder).Assembly;

    internal static readonly Assembly PurchasingContracts =
        typeof(Purchasing.Contracts.Interfaces.IPurchaseOrderReader).Assembly;

    internal static readonly Assembly PurchasingApplication =
        typeof(Purchasing.Application.Commands.CreatePurchaseOrderCommandHandler).Assembly;

    internal static readonly Assembly PurchasingInfrastructure =
        typeof(Purchasing.Infrastructure.PurchasingInfrastructureAssemblyMarker).Assembly;

    internal static IReadOnlyList<Assembly> AllPurchasingAssemblies =>
    [
        PurchasingDomain,
        PurchasingContracts,
        PurchasingApplication,
        PurchasingInfrastructure
        // Purchasing.UI excluded - net10.0-windows TFM gap
    ];

    // Pricing module assemblies (Stage 8)
    // Note: Pricing.UI is net10.0-windows and cannot be referenced here (TFM gap).
    internal static readonly Assembly PricingDomain =
        typeof(Pricing.Domain.Entities.Price).Assembly;

    internal static readonly Assembly PricingContracts =
        typeof(Pricing.Contracts.Interfaces.IPriceResolver).Assembly;

    internal static readonly Assembly PricingApplication =
        typeof(Pricing.Application.Commands.CreatePriceCommandHandler).Assembly;

    internal static readonly Assembly PricingInfrastructure =
        typeof(Pricing.Infrastructure.PricingInfrastructureAssemblyMarker).Assembly;

    internal static IReadOnlyList<Assembly> AllPricingAssemblies =>
    [
        PricingDomain,
        PricingContracts,
        PricingApplication,
        PricingInfrastructure
        // Pricing.UI excluded - net10.0-windows TFM gap
    ];

    // Payments module assemblies (Stage 8)
    // Note: Payments.UI is net10.0-windows and cannot be referenced here (TFM gap).
    internal static readonly Assembly PaymentsDomain =
        typeof(Payments.Domain.Entities.Payment).Assembly;

    internal static readonly Assembly PaymentsContracts =
        typeof(Payments.Contracts.Interfaces.IPaymentService).Assembly;

    internal static readonly Assembly PaymentsApplication =
        typeof(Payments.Application.Commands.RecordPaymentCommandHandler).Assembly;

    internal static readonly Assembly PaymentsInfrastructure =
        typeof(Payments.Infrastructure.PaymentsInfrastructureAssemblyMarker).Assembly;

    internal static IReadOnlyList<Assembly> AllPaymentsAssemblies =>
    [
        PaymentsDomain,
        PaymentsContracts,
        PaymentsApplication,
        PaymentsInfrastructure
        // Payments.UI excluded - net10.0-windows TFM gap
    ];

    // Users module assemblies (Stage 8)
    // Note: Users.UI is net10.0-windows and cannot be referenced here (TFM gap).
    internal static readonly Assembly UsersDomain =
        typeof(Users.Domain.Entities.User).Assembly;

    internal static readonly Assembly UsersContracts =
        typeof(Users.Contracts.Interfaces.IUserLookup).Assembly;

    internal static readonly Assembly UsersApplication =
        typeof(Users.Application.Commands.CreateUserCommandHandler).Assembly;

    internal static readonly Assembly UsersInfrastructure =
        typeof(Users.Infrastructure.UsersInfrastructureAssemblyMarker).Assembly;

    internal static IReadOnlyList<Assembly> AllUsersAssemblies =>
    [
        UsersDomain,
        UsersContracts,
        UsersApplication,
        UsersInfrastructure
        // Users.UI excluded - net10.0-windows TFM gap
    ];

    // Audit module assemblies (Stage 8)
    // Note: Audit.UI is net10.0-windows and cannot be referenced here (TFM gap).
    internal static readonly Assembly AuditDomain =
        typeof(Audit.Domain.Entities.AuditEntry).Assembly;

    internal static readonly Assembly AuditContracts =
        typeof(Audit.Contracts.Interfaces.IAuditRecorder).Assembly;

    internal static readonly Assembly AuditApplication =
        typeof(Audit.Application.Commands.RecordAuditEntryCommandHandler).Assembly;

    internal static readonly Assembly AuditInfrastructure =
        typeof(Audit.Infrastructure.AuditInfrastructureAssemblyMarker).Assembly;

    internal static IReadOnlyList<Assembly> AllAuditAssemblies =>
    [
        AuditDomain,
        AuditContracts,
        AuditApplication,
        AuditInfrastructure
        // Audit.UI excluded - net10.0-windows TFM gap
    ];

    // Fiscal module assemblies (MISS-11). Fiscal.UI is net10.0-windows and cannot be referenced here (TFM gap).
    internal static readonly Assembly FiscalDomain = typeof(Fiscal.Domain.Entities.FiscalSettings).Assembly;
    internal static readonly Assembly FiscalContracts = typeof(Fiscal.Contracts.Interfaces.IFiscalSetupReader).Assembly;
    internal static readonly Assembly FiscalApplication = typeof(Fiscal.Application.Commands.SaveFiscalSettingsCommandHandler).Assembly;
    internal static readonly Assembly FiscalInfrastructure = typeof(Fiscal.Infrastructure.FiscalInfrastructureAssemblyMarker).Assembly;

    internal static readonly Assembly FiscalEgypt = typeof(Fiscal.Egypt.EgyptCountryPart).Assembly;   // MISS-11c: Egypt's part
    internal static readonly Assembly FiscalSaudi = typeof(Fiscal.Saudi.SaudiCountryPart).Assembly;   // MISS-11d: Saudi Arabia's part
    internal static IReadOnlyList<Assembly> FiscalCountryParts => [FiscalEgypt, FiscalSaudi];

    internal static IReadOnlyList<Assembly> AllFiscalAssemblies => [FiscalDomain, FiscalContracts, FiscalApplication, FiscalInfrastructure, FiscalEgypt, FiscalSaudi];

    // CustomerAccounts module assemblies (MISS-12: selling on credit). No UI project yet (12c).
    internal static readonly Assembly CustomerAccountsDomain = typeof(CustomerAccounts.Domain.Entities.CustomerAccount).Assembly;
    internal static readonly Assembly CustomerAccountsContracts = typeof(CustomerAccounts.Contracts.Interfaces.ICustomerAccountReader).Assembly;
    internal static readonly Assembly CustomerAccountsApplication = typeof(CustomerAccounts.Application.Commands.SetCreditTermsCommandHandler).Assembly;
    internal static readonly Assembly CustomerAccountsInfrastructure = typeof(CustomerAccounts.Infrastructure.CustomerAccountsInfrastructureAssemblyMarker).Assembly;

    internal static IReadOnlyList<Assembly> AllCustomerAccountsAssemblies => [CustomerAccountsDomain, CustomerAccountsContracts, CustomerAccountsApplication, CustomerAccountsInfrastructure];

    // Accounting module assemblies (MISS-13: accounting-lite). Its UI (net10.0-windows) is checked through its .csproj.
    internal static readonly Assembly AccountingDomain = typeof(Accounting.Domain.Entities.Expense).Assembly;
    internal static readonly Assembly AccountingContracts = typeof(Accounting.Contracts.Interfaces.IAccountingCashDesk).Assembly;
    internal static readonly Assembly AccountingApplication = typeof(Accounting.Application.Commands.ExpenseCommandsHandler).Assembly;
    internal static readonly Assembly AccountingInfrastructure = typeof(Accounting.Infrastructure.AccountingInfrastructureAssemblyMarker).Assembly;

    internal static IReadOnlyList<Assembly> AllAccountingAssemblies => [AccountingDomain, AccountingContracts, AccountingApplication, AccountingInfrastructure];

    // CashManagement module assemblies (Stage 8)
    // Note: CashManagement.UI is net10.0-windows and cannot be referenced here (TFM gap).
    internal static readonly Assembly CashManagementDomain =
        typeof(CashManagement.Domain.Entities.CashSession).Assembly;

    internal static readonly Assembly CashManagementContracts =
        typeof(CashManagement.Contracts.Interfaces.ICashMovementRecorder).Assembly;

    internal static readonly Assembly CashManagementApplication =
        typeof(CashManagement.Application.Commands.OpenCashSessionCommandHandler).Assembly;

    internal static readonly Assembly CashManagementInfrastructure =
        typeof(CashManagement.Infrastructure.CashManagementInfrastructureAssemblyMarker).Assembly;

    internal static IReadOnlyList<Assembly> AllCashManagementAssemblies =>
    [
        CashManagementDomain,
        CashManagementContracts,
        CashManagementApplication,
        CashManagementInfrastructure
        // CashManagement.UI excluded - net10.0-windows TFM gap
    ];

    // Reporting module assemblies (Stage 8)
    // Note: Reporting.UI is net10.0-windows and cannot be referenced here (TFM gap).
    internal static readonly Assembly ReportingDomain =
        typeof(Reporting.Domain.Calculations.SalesCalculator).Assembly;

    internal static readonly Assembly ReportingContracts =
        typeof(Reporting.Contracts.Interfaces.IReportProvider).Assembly;

    internal static readonly Assembly ReportingApplication =
        typeof(Reporting.Application.Queries.GetSalesReportQueryHandler).Assembly;

    internal static readonly Assembly ReportingInfrastructure =
        typeof(Reporting.Infrastructure.ReportingInfrastructureAssemblyMarker).Assembly;

    internal static IReadOnlyList<Assembly> AllReportingAssemblies =>
    [
        ReportingDomain,
        ReportingContracts,
        ReportingApplication,
        ReportingInfrastructure
        // Reporting.UI excluded - net10.0-windows TFM gap
    ];

    internal static IReadOnlyList<Assembly> AllProjectAssemblies =>
    [
        .. AllPlatformAssemblies,
        .. AllClientAssemblies,
        .. AllModuleAssemblies,
        LicensingContracts,
        ClientLicensingHttp,
        .. AllLicenseServerAssemblies,
        SecurityEs256,
        SecurityEs256Signing,
        UpdatesContracts,
        UpdatesPackage,
        ClientUpdaterHttp,
        UpdateServerApplication,
        ModulePackager,
        UpdatePublisher,
        .. AllCloudServerAssemblies,
        ClientHardware,
        ClientSecurity,
        SecurityBackupEnvelope,
        SecurityBackupEnvelopeRecovery,
        BackupEscrowRecoveryTool,
        ClientCloudBackupHttp
    ];

    // -----------------------------------------------------------------------
    // Server administration, cloud backup and shared server infrastructure (Stage 9)
    // Note: AdminPortal.Api and BackupServer.Api are ASP.NET Core hosts and are not referenced here.
    // -----------------------------------------------------------------------
    // -----------------------------------------------------------------------
    // Hardware adapters (Stage 10). Client.Hardware is a plain net10.0 library.
    // -----------------------------------------------------------------------
    internal static readonly Assembly ClientHardware =
        typeof(Client.Hardware.ClientHardwareAssemblyMarker).Assembly;

    // Stage 11: client-side data protection (DPAPI). Plain net10.0 library.
    internal static readonly Assembly ClientSecurity =
        typeof(Client.Security.ClientSecurityAssemblyMarker).Assembly;

    internal static readonly Assembly CloudContracts =
        typeof(Cloud.Contracts.ApiError).Assembly;

    internal static readonly Assembly CloudInfrastructure =
        typeof(Cloud.Infrastructure.CloudInfrastructureExtensions).Assembly;

    internal static readonly Assembly AdminPortalApplication =
        typeof(AdminPortal.Application.AdminActor).Assembly;

    internal static readonly Assembly BackupServerApplication =
        typeof(BackupServer.Application.BackupService).Assembly;

    /// <summary>Stage 9 additions (the Stage 6/7 server assemblies are already in <see cref="AllProjectAssemblies"/>).</summary>
    internal static IReadOnlyList<Assembly> AllCloudServerAssemblies =>
    [
        CloudContracts,
        CloudInfrastructure,
        AdminPortalApplication,
        BackupServerApplication
    ];
}
