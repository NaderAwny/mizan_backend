using Mizan.Core.Enums;
using Mizan.Core.Exceptions;

namespace Mizan.Core.Entities;

/// <summary>
/// حدث دفع ملتقط من إشعار محفظة/بنك على جهاز صاحب المحل (Sprint 3).
/// يفضل Pending لحد ما صاحب المحل يأكده أو يتجاهله — مفيش تسجيل تلقائي في الفلوس.
/// النص الخام للإشعار ما بيترفعش للسيرفر، المستخرج بس هو اللي بيتخزن هنا.
/// </summary>
public class ImportedPaymentEvent
{
    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public ImportedPaymentProvider Provider { get; private set; }
    public decimal Amount { get; private set; }
    public ImportedPaymentDirection Direction { get; private set; }
    public string? SenderName { get; private set; }
    public string? SenderPhone { get; private set; }
    public string? ExternalReference { get; private set; }
    public DateTime OccurredAt { get; private set; }
    public decimal? Confidence { get; private set; }
    public ImportedPaymentStatus Status { get; private set; } = ImportedPaymentStatus.Pending;
    public Guid? TransactionId { get; private set; }
    public Guid? ContactId { get; private set; }
    public Guid? InstallmentId { get; private set; }
    public DateTime? ConfirmedAt { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    // Navigation properties
    public User? Owner { get; private set; }
    public Transaction? Transaction { get; private set; }
    public Contact? Contact { get; private set; }
    public Installment? Installment { get; private set; }

    private ImportedPaymentEvent() { } // Required for EF Core

    public static ImportedPaymentEvent Create(
        Guid ownerUserId,
        ImportedPaymentProvider provider,
        decimal amount,
        ImportedPaymentDirection direction,
        DateTime occurredAt,
        string? senderName = null,
        string? senderPhone = null,
        string? externalReference = null,
        decimal? confidence = null)
    {
        if (ownerUserId == Guid.Empty)
            throw new DomainException("معرف المستخدم غير صالح");

        if (!Enum.IsDefined(provider))
            throw new DomainException("مصدر الدفع غير صالح");

        if (!Enum.IsDefined(direction))
            throw new DomainException("اتجاه الدفع غير صالح");

        if (amount <= 0)
            throw new DomainException("المبلغ يجب أن يكون أكبر من صفر");

        if (amount > 999999999m)
            throw new DomainException("المبلغ يتجاوز الحد المسموح");

        if (occurredAt == default)
            throw new DomainException("وقت العملية مطلوب");

        // إشعار من المستقبل غالباً خطأ استخراج/ساعة جهاز — نسمح بهامش يوم واحد زي المعاملات.
        if (occurredAt > DateTime.UtcNow.AddDays(1))
            throw new DomainException("وقت العملية لا يمكن أن يكون في المستقبل");

        var processedSenderName = NormalizeOptional(senderName, 200, "اسم المرسل يتجاوز الحد المسموح");
        var processedSenderPhone = NormalizeOptional(senderPhone, 30, "رقم المرسل يتجاوز الحد المسموح");
        var processedExternalReference = NormalizeOptional(externalReference, 100, "الرقم المرجعي يتجاوز الحد المسموح");

        if (confidence.HasValue && (confidence.Value < 0 || confidence.Value > 1))
            throw new DomainException("درجة الثقة يجب أن تكون بين 0 و 1");

        var now = DateTime.UtcNow;

        return new ImportedPaymentEvent
        {
            Id = Guid.NewGuid(),
            OwnerUserId = ownerUserId,
            Provider = provider,
            Amount = amount,
            Direction = direction,
            SenderName = processedSenderName,
            SenderPhone = processedSenderPhone,
            ExternalReference = processedExternalReference,
            // وقت من غير منطقة زمنية يعتبر UTC، ووقت بـ offset يتحول لـ UTC فعلياً.
            OccurredAt = occurredAt.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(occurredAt, DateTimeKind.Utc)
                : occurredAt.ToUniversalTime(),
            Confidence = confidence,
            Status = ImportedPaymentStatus.Pending,
            TransactionId = null,
            ContactId = null,
            InstallmentId = null,
            ConfirmedAt = null,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    /// <summary>
    /// ربط الحدث بالمعاملة المسجلة قبل دفع القسط، عشان إعادة التأكيد بعد أي فشل
    /// جزئي ما تسجلش معاملة تانية (idempotency).
    /// </summary>
    public void LinkTransaction(Guid transactionId, Guid? contactId, Guid? installmentId)
    {
        if (Status == ImportedPaymentStatus.Ignored)
            throw new DomainException("لا يمكن تأكيد عملية تم تجاهلها");

        if (transactionId == Guid.Empty)
            throw new DomainException("معرف المعاملة غير صالح");

        if (TransactionId.HasValue && TransactionId.Value != transactionId)
            throw new DomainException("العملية مرتبطة بمعاملة أخرى بالفعل");

        TransactionId = transactionId;
        ContactId = contactId;
        InstallmentId = installmentId;
        UpdatedAt = DateTime.UtcNow;
    }

    public void Confirm()
    {
        if (Status == ImportedPaymentStatus.Confirmed)
            return; // idempotent — التأكيد المكرر يرجع نفس النتيجة من غير تسجيل مزدوج

        if (Status == ImportedPaymentStatus.Ignored)
            throw new DomainException("لا يمكن تأكيد عملية تم تجاهلها");

        if (!TransactionId.HasValue)
            throw new DomainException("لا يمكن تأكيد عملية غير مرتبطة بمعاملة");

        Status = ImportedPaymentStatus.Confirmed;
        ConfirmedAt = DateTime.UtcNow;
        UpdatedAt = DateTime.UtcNow;
    }

    public void Ignore()
    {
        if (Status == ImportedPaymentStatus.Ignored)
            return; // idempotent

        if (Status == ImportedPaymentStatus.Confirmed)
            throw new DomainException("لا يمكن تجاهل عملية تم تأكيدها وتسجيلها");

        Status = ImportedPaymentStatus.Ignored;
        UpdatedAt = DateTime.UtcNow;
    }

    private static string? NormalizeOptional(string? value, int maxLength, string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
            throw new DomainException(errorMessage);

        return trimmed;
    }
}
