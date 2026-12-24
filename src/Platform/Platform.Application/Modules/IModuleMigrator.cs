using Platform.Core.Modules;

namespace Platform.Application.Modules;

/// <summary>
/// A module's OWN data changes (schema migrations), so they can run under the protection of the update system (PKG-02). The implementation
/// belongs to the module and touches only that module's tables. It runs in the version that brings the changes: the version being
/// replaced cannot do it, because the changes are compiled into the new one.
/// </summary>
public interface IModuleMigrator
{
    ModuleId ModuleId { get; }

    /// <summary>The changes this version of the module brings that the data does not have yet; empty = nothing to do. Changes nothing.</summary>
    Task<IReadOnlyList<string>> GetPendingAsync(CancellationToken cancellationToken = default);

    /// <summary>Every change this version of the module knows.</summary>
    IReadOnlyCollection<string> Known => [];

    /// <summary>Every change the shop's data has had, whichever module made it (the modules share one database and one history).</summary>
    Task<IReadOnlyList<string>> GetAppliedAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);

    /// <summary>Applies the pending changes. Throws when it cannot; the caller then puts the data back.</summary>
    Task MigrateAsync(CancellationToken cancellationToken = default);
}
