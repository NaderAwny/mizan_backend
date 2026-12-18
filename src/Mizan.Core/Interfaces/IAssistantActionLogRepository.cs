using Mizan.Core.Entities;

namespace Mizan.Core.Interfaces;

public interface IAssistantActionLogRepository
{
    Task AddAsync(AssistantActionLog log, CancellationToken cancellationToken = default);

    /// <summary>فصل سجل فشل حفظه عن التتبع حتى لا يفسد أي SaveChanges لاحق في نفس الطلب.</summary>
    void Detach(AssistantActionLog log);

    /// <summary>عدد أوامر المساعد المقبولة للمالك في الفترة [fromUtc, toUtcExclusive) — أساس سقف الاستخدام اليومي.</summary>
    Task<int> CountAcceptedCommandsAsync(
        Guid ownerUserId,
        DateTime fromUtc,
        DateTime toUtcExclusive,
        CancellationToken cancellationToken = default);

    /// <summary>أحدث سجلات المساعد للمالك (تدقيق/اختبار)، الأحدث أولاً.</summary>
    Task<IReadOnlyList<AssistantActionLog>> GetRecentByOwnerAsync(
        Guid ownerUserId,
        int take = 50,
        CancellationToken cancellationToken = default);
}
