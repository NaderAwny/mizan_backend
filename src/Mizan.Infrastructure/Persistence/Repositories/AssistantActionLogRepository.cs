using Microsoft.EntityFrameworkCore;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Interfaces;

namespace Mizan.Infrastructure.Persistence.Repositories;

public class AssistantActionLogRepository : IAssistantActionLogRepository
{
    private readonly MizanDbContext _context;
    private readonly DbSet<AssistantActionLog> _dbSet;

    public AssistantActionLogRepository(MizanDbContext context)
    {
        _context = context;
        _dbSet = context.Set<AssistantActionLog>();
    }

    public async Task AddAsync(AssistantActionLog log, CancellationToken cancellationToken = default)
    {
        await _dbSet.AddAsync(log, cancellationToken);
    }

    public void Detach(AssistantActionLog log)
    {
        _context.Entry(log).State = EntityState.Detached;
    }

    public async Task<int> CountAcceptedCommandsAsync(
        Guid ownerUserId,
        DateTime fromUtc,
        DateTime toUtcExclusive,
        CancellationToken cancellationToken = default)
    {
        return await _dbSet
            .AsNoTracking()
            .CountAsync(l => l.OwnerUserId == ownerUserId
                          && l.EventType == AssistantLogEventType.Command
                          && l.Result == AssistantLogResult.Accepted
                          && l.CreatedAt >= fromUtc
                          && l.CreatedAt < toUtcExclusive,
                cancellationToken);
    }

    public async Task<IReadOnlyList<AssistantActionLog>> GetRecentByOwnerAsync(
        Guid ownerUserId,
        int take = 50,
        CancellationToken cancellationToken = default)
    {
        return await _dbSet
            .AsNoTracking()
            .Where(l => l.OwnerUserId == ownerUserId)
            .OrderByDescending(l => l.CreatedAt)
            .Take(take)
            .ToListAsync(cancellationToken);
    }
}
