using Microsoft.EntityFrameworkCore;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Interfaces;

namespace Mizan.Infrastructure.Persistence.Repositories;

public class OutboundReminderRepository : IOutboundReminderRepository
{
    private readonly MizanDbContext _context;
    private readonly DbSet<OutboundReminder> _dbSet;

    public OutboundReminderRepository(MizanDbContext context)
    {
        _context = context;
        _dbSet = context.Set<OutboundReminder>();
    }

    public async Task<OutboundReminder?> GetByIdAsync(Guid id, Guid ownerUserId, CancellationToken cancellationToken = default)
    {
        return await _dbSet
            .Include(r => r.Contact)
            .Include(r => r.Installment)
            .FirstOrDefaultAsync(r => r.Id == id && r.OwnerUserId == ownerUserId, cancellationToken);
    }

    public async Task<IReadOnlyList<OutboundReminder>> GetByInstallmentIdsAsync(
        IReadOnlyList<Guid> installmentIds,
        ReminderChannel channel,
        CancellationToken cancellationToken = default)
    {
        if (installmentIds.Count == 0)
            return new List<OutboundReminder>();

        return await _dbSet
            .Where(r => installmentIds.Contains(r.InstallmentId) && r.Channel == channel)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<OutboundReminder>> GetQueuedByOwnerAsync(
        Guid ownerUserId,
        CancellationToken cancellationToken = default)
    {
        return await _dbSet
            .Include(r => r.Contact)
            .Include(r => r.Installment)
                .ThenInclude(i => i!.Transaction)
            .Where(r => r.OwnerUserId == ownerUserId
                     && r.Status == OutboundReminderStatus.Queued)
            .OrderBy(r => r.Installment!.DueDate)
            .ThenBy(r => r.QueuedAt)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<OutboundReminder>> GetSentByOwnerSinceAsync(
        Guid ownerUserId,
        DateTime sentFromUtc,
        CancellationToken cancellationToken = default)
    {
        return await _dbSet
            .Include(r => r.Installment)
            .Where(r => r.OwnerUserId == ownerUserId
                     && r.SentAt != null
                     && r.SentAt >= sentFromUtc)
            .AsNoTracking()
            .ToListAsync(cancellationToken);
    }

    public async Task<OutboundReminder?> GetByProviderMessageIdAsync(
        string providerMessageId,
        CancellationToken cancellationToken = default)
    {
        return await _dbSet
            .Include(r => r.Contact)
            .Include(r => r.Installment)
                .ThenInclude(i => i!.Transaction)
            .FirstOrDefaultAsync(r => r.ProviderMessageId == providerMessageId, cancellationToken);
    }

    public async Task<IReadOnlyList<OutboundReminder>> GetRecentSentByChannelAsync(
        ReminderChannel channel,
        DateTime sentFromUtc,
        CancellationToken cancellationToken = default)
    {
        return await _dbSet
            .Include(r => r.Contact)
            .Include(r => r.Installment)
                .ThenInclude(i => i!.Transaction)
            .Where(r => r.Channel == channel
                     && r.SentAt != null
                     && r.SentAt >= sentFromUtc
                     && (r.Status == OutboundReminderStatus.Sent
                         || r.Status == OutboundReminderStatus.Delivered
                         || r.Status == OutboundReminderStatus.Replied))
            .OrderByDescending(r => r.SentAt)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<OutboundReminder>> GetByInstallmentIdAsync(
        Guid installmentId,
        Guid ownerUserId,
        CancellationToken cancellationToken = default)
    {
        return await _dbSet
            .Include(r => r.Contact)
            .Where(r => r.InstallmentId == installmentId && r.OwnerUserId == ownerUserId)
            .ToListAsync(cancellationToken);
    }

    public async Task AddAsync(OutboundReminder reminder, CancellationToken cancellationToken = default)
    {
        await _dbSet.AddAsync(reminder, cancellationToken);
    }

    public void Update(OutboundReminder reminder)
    {
        _dbSet.Update(reminder);
    }
}
