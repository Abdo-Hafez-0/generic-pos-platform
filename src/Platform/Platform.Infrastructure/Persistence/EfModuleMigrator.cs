using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Application.Modules;
using Platform.Core.Modules;

namespace Platform.Infrastructure.Persistence;

/// <summary>
/// PKG-02: the <see cref="IModuleMigrator"/> of a module that keeps its tables with EF Core: the pending migrations of the module's OWN
/// context, compiled into the module's own assembly. Another module's tables are never touched, because the context does not know them.
/// </summary>
public sealed class EfModuleMigrator<TContext>(ModuleId moduleId, IServiceScopeFactory scopes) : IModuleMigrator
    where TContext : DbContext
{
    public ModuleId ModuleId { get; } = moduleId;

    public async Task<IReadOnlyList<string>> GetPendingAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        return [.. await scope.ServiceProvider.GetRequiredService<TContext>().Database.GetPendingMigrationsAsync(cancellationToken)];
    }

    public IReadOnlyCollection<string> Known
    {
        get
        {
            using var scope = scopes.CreateScope();
            return [.. scope.ServiceProvider.GetRequiredService<TContext>().Database.GetMigrations()];
        }
    }

    public async Task<IReadOnlyList<string>> GetAppliedAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        return [.. await scope.ServiceProvider.GetRequiredService<TContext>().Database.GetAppliedMigrationsAsync(cancellationToken)];
    }

    public async Task MigrateAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TContext>().Database.MigrateAsync(cancellationToken);
    }
}

public static class ModuleMigratorExtensions
{
    /// <summary>Lets the module's data changes run under the protection of the update system (PKG-02). Every module with tables calls this.</summary>
    public static IServiceCollection AddModuleMigrator<TContext>(this IServiceCollection services, string moduleId) where TContext : DbContext
        => services.AddSingleton<IModuleMigrator>(sp => new EfModuleMigrator<TContext>(new ModuleId(moduleId), sp.GetRequiredService<IServiceScopeFactory>()));
}
