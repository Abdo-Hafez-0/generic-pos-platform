using Inventory.Domain.Entities;

namespace Inventory.Application.Repositories;

/// <summary>MISS-14c: the shop's stock settings (one row; null until first changed).</summary>
public interface IInventorySettingsRepository
{
    Task<InventorySettings?> GetAsync(CancellationToken cancellationToken = default);

    Task AddAsync(InventorySettings settings, CancellationToken cancellationToken = default);
}
