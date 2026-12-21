using Inventory.Application.Repositories;
using Inventory.Domain.Entities;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Repositories;

internal sealed class EfInventorySettingsRepository(InventoryDbContext dbContext) : IInventorySettingsRepository
{
    public Task<InventorySettings?> GetAsync(CancellationToken cancellationToken = default)
        => dbContext.Settings.FirstOrDefaultAsync(s => s.Id == InventorySettings.SingleId, cancellationToken);

    public async Task AddAsync(InventorySettings settings, CancellationToken cancellationToken = default)
        => await dbContext.Settings.AddAsync(settings, cancellationToken);
}
