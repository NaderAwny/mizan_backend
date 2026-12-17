using Microsoft.EntityFrameworkCore;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Interfaces;

namespace Mizan.Infrastructure.Persistence.Repositories;

public class ImportedPaymentEventRepository : IImportedPaymentEventRepository
{
    private readonly MizanDbContext _context;
    private readonly DbSet<ImportedPaymentEvent> _dbSet;

    public ImportedPaymentEventRepository(MizanDbContext context)
    {
        _context = context;
        _dbSet = context.Set<ImportedPaymentEvent>();
    }

    public async Task<ImportedPaymentEvent?> GetByIdAsync(Guid id, Guid ownerUserId, CancellationToken cancellationToken = default)
    {
        return await _dbSet
            .FirstOrDefaultAsync(e => e.Id == id && e.OwnerUserId == ownerUserId, cancellationToken);
    }

    public async Task<ImportedPaymentEvent?> GetByExternalReferenceAsync(
        Guid ownerUserId,
        string externalReference,
        CancellationToken cancellationToken = default)
    {
        return await _dbSet
            .FirstOrDefaultAsync(
                e => e.OwnerUserId == ownerUserId && e.ExternalReference == externalReference,
                cancellationToken);
    }

    public async Task<ImportedPaymentEvent?> GetByFingerprintAsync(
        Guid ownerUserId,
        ImportedPaymentProvider provider,
        decimal amount,
        ImportedPaymentDirection direction,
        string senderPhone,
        DateTime occurredFromUtc,
        DateTime occurredToUtc,
        CancellationToken cancellationToken = default)
    {
        return await _dbSet
            .Where(e => e.OwnerUserId == ownerUserId
                     && e.Provider == provider
                     && e.Amount == amount
                     && e.Direction == direction
                     && e.SenderPhone == senderPhone
                     && e.OccurredAt >= occurredFromUtc
                     && e.OccurredAt <= occurredToUtc)
            .OrderBy(e => e.OccurredAt)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<(IReadOnlyList<ImportedPaymentEvent> Items, int TotalCount)> GetPagedByOwnerAsync(
        Guid ownerUserId,
        ImportedPaymentStatus? status,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var query = _dbSet.Where(e => e.OwnerUserId == ownerUserId);

        if (status.HasValue)
            query = query.Where(e => e.Status == status.Value);

        var totalCount = await query.CountAsync(cancellationToken);

        var items = await query
            .OrderByDescending(e => e.OccurredAt)
            .ThenByDescending(e => e.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        return (items, totalCount);
    }

    public async Task AddAsync(ImportedPaymentEvent paymentEvent, CancellationToken cancellationToken = default)
    {
        await _dbSet.AddAsync(paymentEvent, cancellationToken);
    }

    public void Update(ImportedPaymentEvent paymentEvent)
    {
        _dbSet.Update(paymentEvent);
    }
}
