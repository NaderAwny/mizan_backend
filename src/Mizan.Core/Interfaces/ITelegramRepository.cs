using Mizan.Core.Entities;

namespace Mizan.Core.Interfaces;

public interface ITelegramRepository
{
    Task<TelegramLink?> GetLinkByOwnerAsync(Guid ownerUserId, CancellationToken cancellationToken = default);
    Task<TelegramLink?> GetLinkByChatIdAsync(long chatId, CancellationToken cancellationToken = default);
    Task AddLinkAsync(TelegramLink link, CancellationToken cancellationToken = default);
    void UpdateLink(TelegramLink link);

    Task AddLinkCodeAsync(TelegramLinkCode code, CancellationToken cancellationToken = default);
    Task<TelegramLinkCode?> GetLinkCodeByHashAsync(string codeHash, CancellationToken cancellationToken = default);
    void UpdateLinkCode(TelegramLinkCode code);

    Task<AgentApproval?> GetApprovalByIdAsync(Guid id, Guid ownerUserId, CancellationToken cancellationToken = default);
    Task AddApprovalAsync(AgentApproval approval, CancellationToken cancellationToken = default);
    void UpdateApproval(AgentApproval approval);
}
