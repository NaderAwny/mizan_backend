using Microsoft.EntityFrameworkCore;
using Mizan.Core.Entities;
using Mizan.Core.Interfaces;

namespace Mizan.Infrastructure.Persistence.Repositories;

public class CollectionPromiseRepository : ICollectionPromiseRepository
{
    private readonly DbSet<CollectionPromise> _dbSet;

    public CollectionPromiseRepository(MizanDbContext context)
    {
        _dbSet = context.Set<CollectionPromise>();
    }

    public async Task<IReadOnlyList<CollectionPromise>> GetByOwnerAsync(
        Guid ownerUserId,
        int take,
        CancellationToken cancellationToken = default)
    {
        return await _dbSet
            .Where(p => p.OwnerUserId == ownerUserId)
            .OrderByDescending(p => p.CreatedAt)
            .Take(Math.Clamp(take, 1, 500))
            .AsNoTracking()
            .ToListAsync(cancellationToken);
    }

    public async Task<CollectionPromise?> GetByIdAsync(
        Guid id,
        Guid ownerUserId,
        CancellationToken cancellationToken = default)
    {
        return await _dbSet.FirstOrDefaultAsync(
            p => p.Id == id && p.OwnerUserId == ownerUserId, cancellationToken);
    }

    public async Task AddAsync(CollectionPromise promise, CancellationToken cancellationToken = default)
    {
        await _dbSet.AddAsync(promise, cancellationToken);
    }

    public void Update(CollectionPromise promise)
    {
        _dbSet.Update(promise);
    }
}
