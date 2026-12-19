using Mizan.Core.Entities;

namespace Mizan.Core.Interfaces;

public interface IAgentSettingsRepository
{
    Task<AgentSettings?> GetByOwnerAsync(Guid ownerUserId, CancellationToken cancellationToken = default);
    Task AddAsync(AgentSettings settings, CancellationToken cancellationToken = default);
    void Update(AgentSettings settings);
}
