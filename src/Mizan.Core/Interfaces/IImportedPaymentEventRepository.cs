using Mizan.Core.Entities;
using Mizan.Core.Enums;

namespace Mizan.Core.Interfaces;

public interface IImportedPaymentEventRepository
{
    Task<ImportedPaymentEvent?> GetByIdAsync(Guid id, Guid ownerUserId, CancellationToken cancellationToken = default);

    /// <summary>البحث بالرقم المرجعي لمنع تسجيل نفس التحويل مرتين لنفس المالك.</summary>
    Task<ImportedPaymentEvent?> GetByExternalReferenceAsync(
        Guid ownerUserId,
        string externalReference,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// بصمة محافظة لما مفيش رقم مرجعي: نفس المالك والمصدر والمبلغ والاتجاه ورقم المرسل
    /// ووقت قريب (نافذة زمنية حول occurredAt يحددها المستدعي).
    /// </summary>
    Task<ImportedPaymentEvent?> GetByFingerprintAsync(
        Guid ownerUserId,
        ImportedPaymentProvider provider,
        decimal amount,
        ImportedPaymentDirection direction,
        string senderPhone,
        DateTime occurredFromUtc,
        DateTime occurredToUtc,
        CancellationToken cancellationToken = default);

    Task<(IReadOnlyList<ImportedPaymentEvent> Items, int TotalCount)> GetPagedByOwnerAsync(
        Guid ownerUserId,
        ImportedPaymentStatus? status,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);

    Task AddAsync(ImportedPaymentEvent paymentEvent, CancellationToken cancellationToken = default);

    void Update(ImportedPaymentEvent paymentEvent);
}
