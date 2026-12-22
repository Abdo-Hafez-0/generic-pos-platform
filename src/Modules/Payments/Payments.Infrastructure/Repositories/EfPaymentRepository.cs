using Microsoft.EntityFrameworkCore;
using Payments.Application.Repositories;
using Payments.Domain.Entities;
using Payments.Domain.ValueObjects;
using Payments.Infrastructure.Persistence;

namespace Payments.Infrastructure.Repositories;

internal sealed class EfPaymentRepository(PaymentsDbContext dbContext) : IPaymentRepository
{
    public async Task<Payment?> GetByIdAsync(PaymentId id, CancellationToken cancellationToken = default)
        => await dbContext.Payments.FirstOrDefaultAsync(p => p.Id == id, cancellationToken);

    public async Task AddAsync(Payment payment, CancellationToken cancellationToken = default)
        => await dbContext.Payments.AddAsync(payment, cancellationToken);

    public async Task<IReadOnlyList<Payment>> ListForReferenceAsync(string referenceType, Guid referenceId, CancellationToken cancellationToken = default)
    {
        var type = referenceType.Trim().ToLowerInvariant();
        return await dbContext.Payments.AsNoTracking()
            .Where(p => p.ReferenceType == type && p.ReferenceId == referenceId)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Payment>> ListForReferencesAsync(string referenceType, IReadOnlyCollection<Guid> referenceIds, CancellationToken cancellationToken = default)
    {
        if (referenceIds.Count == 0) return [];
        var (type, ids) = (referenceType.Trim().ToLowerInvariant(), referenceIds.ToList());
        return await dbContext.Payments.AsNoTracking()
            .Where(p => p.ReferenceType == type && ids.Contains(p.ReferenceId))
            .OrderBy(p => p.RecordedAt).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Payment>> ListBetweenAsync(IReadOnlyCollection<string> referenceTypes, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
    {
        var types = referenceTypes.Select(t => t.Trim().ToLowerInvariant()).ToList();
        return await dbContext.Payments.AsNoTracking()
            .Where(p => types.Contains(p.ReferenceType) && p.RecordedAt >= fromUtc && p.RecordedAt <= toUtc)
            .OrderBy(p => p.RecordedAt).ToListAsync(cancellationToken);
    }
}
