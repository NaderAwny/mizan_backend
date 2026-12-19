using Microsoft.EntityFrameworkCore;
using Mizan.Core.Entities;
using Mizan.Core.Interfaces;

namespace Mizan.Infrastructure.Persistence.Repositories;

public class TelegramRepository : ITelegramRepository
{
    private readonly MizanDbContext _context;

    public TelegramRepository(MizanDbContext context)
    {
        _context = context;
    }

    public async Task<TelegramLink?> GetLinkByOwnerAsync(Guid ownerUserId, CancellationToken cancellationToken = default)
    {
        return await _context.Set<TelegramLink>()
            .FirstOrDefaultAsync(l => l.OwnerUserId == ownerUserId, cancellationToken);
    }

    public async Task<TelegramLink?> GetLinkByChatIdAsync(long chatId, CancellationToken cancellationToken = default)
    {
        return await _context.Set<TelegramLink>()
            .FirstOrDefaultAsync(l => l.ChatId == chatId, cancellationToken);
    }

    public async Task AddLinkAsync(TelegramLink link, CancellationToken cancellationToken = default)
    {
        await _context.Set<TelegramLink>().AddAsync(link, cancellationToken);
    }

    public void UpdateLink(TelegramLink link)
    {
        _context.Set<TelegramLink>().Update(link);
    }

    public async Task AddLinkCodeAsync(TelegramLinkCode code, CancellationToken cancellationToken = default)
    {
        await _context.Set<TelegramLinkCode>().AddAsync(code, cancellationToken);
    }

    public async Task<TelegramLinkCode?> GetLinkCodeByHashAsync(string codeHash, CancellationToken cancellationToken = default)
    {
        return await _context.Set<TelegramLinkCode>()
            .FirstOrDefaultAsync(c => c.CodeHash == codeHash, cancellationToken);
    }

    public void UpdateLinkCode(TelegramLinkCode code)
    {
        _context.Set<TelegramLinkCode>().Update(code);
    }

    public async Task<AgentApproval?> GetApprovalByIdAsync(Guid id, Guid ownerUserId, CancellationToken cancellationToken = default)
    {
        return await _context.Set<AgentApproval>()
            .FirstOrDefaultAsync(a => a.Id == id && a.OwnerUserId == ownerUserId, cancellationToken);
    }

    public async Task AddApprovalAsync(AgentApproval approval, CancellationToken cancellationToken = default)
    {
        await _context.Set<AgentApproval>().AddAsync(approval, cancellationToken);
    }

    public void UpdateApproval(AgentApproval approval)
    {
        _context.Set<AgentApproval>().Update(approval);
    }
}
