using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("CustomerAccounts.Tests")]

namespace CustomerAccounts.Infrastructure;

/// <summary>
/// Assembly marker for CustomerAccounts.Infrastructure.
/// Used by Architecture.Tests and migration tooling to locate this assembly.
/// CustomerAccounts.Tests accesses internal types via InternalsVisibleTo for integration testing.
/// </summary>
public sealed class CustomerAccountsInfrastructureAssemblyMarker;
