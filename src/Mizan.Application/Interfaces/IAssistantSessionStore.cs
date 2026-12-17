using Mizan.Core.Entities;

namespace Mizan.Application.Interfaces;

public interface IAssistantSessionStore
{
    Task<AssistantSession?> GetAsync(Guid sessionId, Guid userId, CancellationToken cancellationToken = default);
    Task<AssistantSession> CreateAsync(Guid userId, int idleMinutes = 15, CancellationToken cancellationToken = default);
    Task SaveAsync(AssistantSession session, CancellationToken cancellationToken = default);
    Task DeleteAsync(Guid sessionId, Guid userId, CancellationToken cancellationToken = default);
    Task<int> CleanupExpiredAsync(TimeSpan olderThan, CancellationToken cancellationToken = default);
}
