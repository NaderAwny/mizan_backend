using Microsoft.EntityFrameworkCore;
using Mizan.Core.Entities;
using Mizan.Core.Interfaces;

namespace Mizan.Infrastructure.Persistence.Repositories;

public class AgentSettingsRepository : IAgentSettingsRepository
{
    private readonly DbSet<AgentSettings> _dbSet;

    public AgentSettingsRepository(MizanDbContext context)
    {
        _dbSet = context.Set<AgentSettings>();
    }

    public async Task<AgentSettings?> GetByOwnerAsync(Guid ownerUserId, CancellationToken cancellationToken = default)
    {
        return await _dbSet.FirstOrDefaultAsync(s => s.OwnerUserId == ownerUserId, cancellationToken);
    }

    public async Task AddAsync(AgentSettings settings, CancellationToken cancellationToken = default)
    {
        await _dbSet.AddAsync(settings, cancellationToken);
    }

    public void Update(AgentSettings settings)
    {
        _dbSet.Update(settings);
    }
}
