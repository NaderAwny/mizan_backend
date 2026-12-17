using Mizan.Core.Entities;
using Mizan.Core.Enums;

namespace Mizan.Core.Interfaces;

public interface INotificationRepository
{
    Task<Notification?> GetByIdAsync(Guid id, Guid ownerUserId, CancellationToken cancellationToken = default);
    Task<(IReadOnlyList<Notification> Items, int TotalCount)> GetPagedByOwnerAsync(
        Guid ownerUserId,
        int page,
        int pageSize,
        bool unreadOnly,
        CancellationToken cancellationToken = default);
    Task<int> GetUnreadCountAsync(Guid ownerUserId, CancellationToken cancellationToken = default);
    Task AddAsync(Notification notification, CancellationToken cancellationToken = default);
    Task MarkAllReadAsync(Guid ownerUserId, CancellationToken cancellationToken = default);
    Task<bool> ExistsByTypeSinceAsync(Guid ownerUserId, NotificationType type, DateTime sinceUtc, CancellationToken cancellationToken = default);
}
