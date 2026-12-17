using Mizan.Application.DTOs.ImportedPayments;

namespace Mizan.Application.Interfaces;

/// <summary>
/// استقبال أحداث الدفع الملتقطة من إشعارات المحافظ/البنوك ومراجعتها (Sprint 3).
/// الاقتراح تلقائي، لكن التسجيل في الفلوس دايماً بتأكيد صاحب المحل.
/// </summary>
public interface IImportedPaymentService
{
    /// <summary>تسجيل حدث وارد. التكرار بنفس الرقم المرجعي يرجع الحدث الموجود (idempotent).</summary>
    Task<ImportedPaymentItemResponse> CreateAsync(
        Guid ownerUserId,
        CreateImportedPaymentRequest request,
        CancellationToken cancellationToken = default);

    Task<ImportedPaymentListResponse> GetListAsync(
        Guid ownerUserId,
        string? status,
        int page = 1,
        int pageSize = 50,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// تأكيد الحدث: يسجل معاملة Source=NotificationImport، ولو فيه قسط يدفعه بمسار الدفع الحالي.
    /// التأكيد المكرر idempotent ويرجع نفس المعاملة من غير تسجيل مزدوج.
    /// </summary>
    Task<ImportedPaymentActionResponse> ConfirmAsync(
        Guid ownerUserId,
        Guid id,
        ConfirmImportedPaymentRequest? request,
        CancellationToken cancellationToken = default);

    Task<ImportedPaymentActionResponse> IgnoreAsync(
        Guid ownerUserId,
        Guid id,
        CancellationToken cancellationToken = default);
}
