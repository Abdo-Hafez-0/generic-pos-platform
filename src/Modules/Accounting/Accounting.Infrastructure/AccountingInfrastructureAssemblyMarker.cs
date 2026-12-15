using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Accounting.Tests")]

namespace Accounting.Infrastructure;

/// <summary>
/// Assembly marker for Accounting.Infrastructure.
/// Used by Architecture.Tests and migration tooling to locate this assembly.
/// Accounting.Tests accesses internal types via InternalsVisibleTo for integration testing.
/// </summary>
public sealed class AccountingInfrastructureAssemblyMarker;
