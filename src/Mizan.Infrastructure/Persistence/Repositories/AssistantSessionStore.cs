using Microsoft.EntityFrameworkCore;
using Mizan.Application.Interfaces;
using Mizan.Core.Entities;

namespace Mizan.Infrastructure.Persistence.Repositories;

public class AssistantSessionStore : IAssistantSessionStore
{
    private readonly MizanDbContext _context;

    public AssistantSessionStore(MizanDbContext context)
    {
        _context = context;
    }

    public async Task<AssistantSession?> GetAsync(Guid sessionId, Guid userId, CancellationToken cancellationToken = default)
    {
        return await _context.AssistantSessions
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.UserId == userId, cancellationToken);
    }

    public async Task<AssistantSession> CreateAsync(Guid userId, int idleMinutes = 15, CancellationToken cancellationToken = default)
    {
        var session = AssistantSession.Create(userId, idleMinutes);
        await _context.AssistantSessions.AddAsync(session, cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);
        return session;
    }

    public async Task SaveAsync(AssistantSession session, CancellationToken cancellationToken = default)
    {
        if (_context.Entry(session).State == EntityState.Detached)
        {
            _context.AssistantSessions.Update(session);
        }

        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteAsync(Guid sessionId, Guid userId, CancellationToken cancellationToken = default)
    {
        var session = await GetAsync(sessionId, userId, cancellationToken);
        if (session != null)
        {
            _context.AssistantSessions.Remove(session);
            await _context.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<int> CleanupExpiredAsync(TimeSpan olderThan, CancellationToken cancellationToken = default)
    {
        var cutoff = DateTime.UtcNow.Subtract(olderThan);
        var expiredSessions = await _context.AssistantSessions
            .Where(s => s.ExpiresAt < cutoff)
            .ToListAsync(cancellationToken);

        if (expiredSessions.Count == 0)
            return 0;

        _context.AssistantSessions.RemoveRange(expiredSessions);
        return await _context.SaveChangesAsync(cancellationToken);
    }
}
