using Mizan.Core.Entities;

namespace Mizan.Core.Interfaces;

public interface ICollectionPromiseRepository
{
    Task<IReadOnlyList<CollectionPromise>> GetByOwnerAsync(Guid ownerUserId, int take, CancellationToken cancellationToken = default);
    Task<CollectionPromise?> GetByIdAsync(Guid id, Guid ownerUserId, CancellationToken cancellationToken = default);
    Task AddAsync(CollectionPromise promise, CancellationToken cancellationToken = default);
    void Update(CollectionPromise promise);
}
