namespace Cloud.Contracts.Admin;

// ---- Customers -------------------------------------------------------------------------------------------------

public sealed record CustomerDto(
    Guid Id, string Name, string? ContactName, string? Email, string? Phone, string? Notes,
    bool IsActive, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record CustomerRequest(string Name, string? ContactName, string? Email, string? Phone, string? Notes);

// ---- Licenses --------------------------------------------------------------------------------------------------

public sealed record LicenseDto(
    Guid LicenseId, string CustomerId, string ProductId, string Status,
    DateTimeOffset ValidFrom, DateTimeOffset ValidUntil,
    IReadOnlyList<string> Modules, IReadOnlyList<string> Features,
    Guid? InstallationId, DateTimeOffset? ActivatedAt, DateTimeOffset? LastIssuedAt,
    int Version, bool HasBackupAccess,
    string? Plan = null, IReadOnlyList<string>? Extras = null, bool IsTrial = false);

public sealed record CreateLicenseRequest(
    string CustomerId, string ProductId, DateTimeOffset ValidFrom, DateTimeOffset ValidUntil,
    IReadOnlyList<string>? Modules, IReadOnlyList<string>? Features);

/// <summary>
/// MISS-18: a paid license for a package ("till", "shop", "shop-plus") and extras ("e-receipts", "cloud-backup"). Without dates it starts
/// now and runs for a year. Without a product it is for Matjar itself.
/// </summary>
public sealed record CreatePlanLicenseRequest(
    string CustomerId, string Plan, IReadOnlyList<string>? Extras = null,
    DateTimeOffset? ValidFrom = null, DateTimeOffset? ValidUntil = null, string? ProductId = null);

/// <summary>MISS-18: a trial license: every module for 30 days from now.</summary>
public sealed record CreateTrialLicenseRequest(string CustomerId, string? ProductId = null);

/// <summary>
/// MISS-18: puts a license on a package. The same license stays, so the shop's data does too. <paramref name="ValidUntil"/> moves the
/// expiry later; without it a trial becomes a year from now and a paid license keeps its expiry.
/// </summary>
public sealed record SetPlanRequest(string Plan, IReadOnlyList<string>? Extras = null, DateTimeOffset? ValidUntil = null);

public sealed record PlanDto(string Id, string Name, IReadOnlyList<string> Modules);

/// <summary>What can be sold: the packages, smallest first, and the extras.</summary>
public sealed record PlanListDto(IReadOnlyList<PlanDto> Plans, IReadOnlyList<PlanDto> Extras, int TrialDays);

/// <summary>The activation key is returned ONCE, at creation. The server keeps only its hash.</summary>
public sealed record CreateLicenseResponse(LicenseDto License, string ActivationKey);

public sealed record ExtendLicenseRequest(DateTimeOffset ValidUntil);

public sealed record SetEntitlementsRequest(IReadOnlyList<string>? Modules, IReadOnlyList<string>? Features);

public sealed record StatusChangeRequest(string? Reason);

/// <summary>The backup access token is returned ONCE, when issued. The server keeps only its hash.</summary>
public sealed record BackupTokenResponse(Guid LicenseId, string Token);

/// <summary>
/// MISS-04f: the vendor approves an owner's recovery request after the written identity check (design 5B step 2).
/// <paramref name="Request"/> is the owner's text as received; <paramref name="CheckMethod"/> how the identity was checked (for example
/// "callback to the phone number on the customer record"); <paramref name="Contact"/> who was spoken to; <paramref name="Notes"/> anything else.
/// </summary>
public sealed record EscrowRecoveryApprovalRequest(string? Request, string? CheckMethod, string? Contact, string? Notes);

/// <summary>The approved recovery text for the offline escrow tool (never a key: the server holds no escrow key).</summary>
public sealed record EscrowRecoveryApprovalResponse(Guid BackupId, Guid LicenseId, string CustomerId, string ApprovedRecovery);

public sealed record InstallationDto(
    Guid InstallationId, Guid LicenseId, string CustomerId, string ProductId, string LicenseStatus,
    DateTimeOffset? ActivatedAt, DateTimeOffset? LastIssuedAt);

// ---- Module registry & packages --------------------------------------------------------------------------------

public sealed record ModuleDto(
    string ModuleId, string DisplayName, string Description, string Category, bool IsActive,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, string? LatestVersion, int PublishedVersions);

public sealed record RegisterModuleRequest(string ModuleId, string DisplayName, string? Description, string? Category);

public sealed record UpdateModuleRequest(string DisplayName, string? Description);

public sealed record ModuleDetailDto(ModuleDto Module, IReadOnlyList<PackageDto> Packages);

public sealed record PackageDto(
    Guid PackageId, string PackageType, string TargetId, string Version, string TargetFramework,
    string MinimumHostVersion, long SizeBytes, string Sha256, string KeyId, string Publisher, string Status,
    string? ReleaseNotes, DateTimeOffset PublishedAt, string PublishedBy, DateTimeOffset? WithdrawnAt);

// ---- Administration --------------------------------------------------------------------------------------------

public sealed record AuditEntryDto(Guid Id, DateTimeOffset At, string Actor, string Action, string EntityType, string EntityId, string Summary);

public sealed record DashboardDto(
    int Customers, int ActiveCustomers,
    int Licenses, int ActiveLicenses, int SuspendedLicenses, int RevokedLicenses, int Installations,
    int Modules, int PublishedPackages, int WithdrawnPackages,
    int Backups, long BackupBytes);
