using Mizan.Core.Entities;
using Mizan.Core.Enums;

namespace Mizan.Core.Interfaces;

public interface IOutboundReminderRepository
{
    Task<OutboundReminder?> GetByIdAsync(Guid id, Guid ownerUserId, CancellationToken cancellationToken = default);

    /// <summary>كل تذكيرات القناة للأقساط المطلوبة (لمنع التكرار لنفس Installment + Stage + Channel).</summary>
    Task<IReadOnlyList<OutboundReminder>> GetByInstallmentIdsAsync(
        IReadOnlyList<Guid> installmentIds,
        ReminderChannel channel,
        CancellationToken cancellationToken = default);

    /// <summary>التذكيرات المنتظرة للمالك مع القسط والمعاملة والعميل لبناء قائمة الإرسال.</summary>
    Task<IReadOnlyList<OutboundReminder>> GetQueuedByOwnerAsync(
        Guid ownerUserId,
        CancellationToken cancellationToken = default);

    /// <summary>التذكيرات المرسلة للمالك منذ تاريخ معين مع القسط لحساب نتيجة التحصيل.</summary>
    Task<IReadOnlyList<OutboundReminder>> GetSentByOwnerSinceAsync(
        Guid ownerUserId,
        DateTime sentFromUtc,
        CancellationToken cancellationToken = default);

    /// <summary>تذكير بمعرف رسالة المزود (لربط حالات التسليم في Webhook واتساب).</summary>
    Task<OutboundReminder?> GetByProviderMessageIdAsync(
        string providerMessageId,
        CancellationToken cancellationToken = default);

    /// <summary>تذكيرات مرسلة حديثاً بقناة معينة مع العميل والقسط (لمطابقة ردود واتساب برقم الهاتف).</summary>
    Task<IReadOnlyList<OutboundReminder>> GetRecentSentByChannelAsync(
        ReminderChannel channel,
        DateTime sentFromUtc,
        CancellationToken cancellationToken = default);

    /// <summary>كل تذكيرات مالك لقسط معين (لإيقاف السلسلة عند الرد/الدفع).</summary>
    Task<IReadOnlyList<OutboundReminder>> GetByInstallmentIdAsync(
        Guid installmentId,
        Guid ownerUserId,
        CancellationToken cancellationToken = default);

    Task AddAsync(OutboundReminder reminder, CancellationToken cancellationToken = default);

    void Update(OutboundReminder reminder);
}
