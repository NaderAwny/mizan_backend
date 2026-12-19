using Microsoft.EntityFrameworkCore;
using Mizan.Core.Entities;
using Mizan.Core.Interfaces;

namespace Mizan.Infrastructure.Persistence.Repositories;

public class CollectionReminderRepository : ICollectionReminderRepository
{
    private readonly MizanDbContext _context;

    public CollectionReminderRepository(MizanDbContext context)
    {
        _context = context;
    }

    public async Task<ContactTelegramLink?> GetCustomerLinkByContactAsync(
        Guid ownerUserId, Guid contactId, CancellationToken cancellationToken = default)
    {
        return await _context.Set<ContactTelegramLink>()
            .FirstOrDefaultAsync(
                l => l.OwnerUserId == ownerUserId && l.ContactId == contactId,
                cancellationToken);
    }

    public async Task<IReadOnlyList<ContactTelegramLink>> GetCustomerLinksByChatIdAsync(
        long chatId, CancellationToken cancellationToken = default)
    {
        return await _context.Set<ContactTelegramLink>()
            .Where(l => l.ChatId == chatId)
            .ToListAsync(cancellationToken);
    }

    public async Task AddCustomerLinkAsync(
        ContactTelegramLink link, CancellationToken cancellationToken = default)
    {
        await _context.Set<ContactTelegramLink>().AddAsync(link, cancellationToken);
    }

    public void UpdateCustomerLink(ContactTelegramLink link)
    {
        _context.Set<ContactTelegramLink>().Update(link);
    }

    public async Task AddCustomerLinkTokenAsync(
        ContactTelegramLinkToken token, CancellationToken cancellationToken = default)
    {
        await _context.Set<ContactTelegramLinkToken>().AddAsync(token, cancellationToken);
    }

    public async Task<ContactTelegramLinkToken?> GetCustomerLinkTokenByHashAsync(
        string tokenHash, CancellationToken cancellationToken = default)
    {
        return await _context.Set<ContactTelegramLinkToken>()
            .FirstOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);
    }

    public async Task<IReadOnlyList<ContactTelegramLinkToken>> GetUnusedCustomerLinkTokensAsync(
        Guid ownerUserId, Guid contactId, CancellationToken cancellationToken = default)
    {
        return await _context.Set<ContactTelegramLinkToken>()
            .Where(t => t.OwnerUserId == ownerUserId
                        && t.ContactId == contactId
                        && t.UsedAt == null
                        && t.RevokedAt == null)
            .ToListAsync(cancellationToken);
    }

    public void UpdateCustomerLinkToken(ContactTelegramLinkToken token)
    {
        _context.Set<ContactTelegramLinkToken>().Update(token);
    }

    public async Task AddReminderLogAsync(
        CollectionReminderLog log, CancellationToken cancellationToken = default)
    {
        await _context.Set<CollectionReminderLog>().AddAsync(log, cancellationToken);
    }

    public async Task<IReadOnlyList<CollectionReminderLog>> GetReminderLogsAsync(
        Guid ownerUserId, Guid contactId, int take, CancellationToken cancellationToken = default)
    {
        return await _context.Set<CollectionReminderLog>()
            .Where(l => l.OwnerUserId == ownerUserId && l.ContactId == contactId)
            .OrderByDescending(l => l.CreatedAt)
            .Take(take > 0 ? take : 20)
            .ToListAsync(cancellationToken);
    }
}
