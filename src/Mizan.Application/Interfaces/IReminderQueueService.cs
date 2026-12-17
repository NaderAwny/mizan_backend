using Mizan.Application.DTOs.Reminders;

namespace Mizan.Application.Interfaces;

public interface IReminderQueueService
{
    /// <summary>يولّد (idempotently) تذكيرات واتساب النهاردة ويرجع القائمة المنتظرة للإرسال.</summary>
    Task<TodayReminderQueueResponse> GetTodayQueueAsync(Guid ownerUserId, CancellationToken cancellationToken = default);

    Task<ReminderActionResponse> MarkSentAsync(Guid ownerUserId, Guid reminderId, CancellationToken cancellationToken = default);

    Task<ReminderActionResponse> SkipAsync(Guid ownerUserId, Guid reminderId, string? reason, CancellationToken cancellationToken = default);
}
