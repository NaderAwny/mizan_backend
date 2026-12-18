using Mizan.Core.Enums;
using Mizan.Core.Exceptions;

namespace Mizan.Core.Entities;

/// <summary>
/// تذكير صادر لعميل مدين (واتساب يدوي في Sprint 1، وقنوات أخرى لاحقاً).
/// كل تذكير مرتبط بقسط ومرحلة (Stage) واحدة فقط لمنع التكرار،
/// وهو أساس قياس نتيجة التحصيل بعد التذكير (RaaS).
/// </summary>
public class OutboundReminder
{
    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public Guid ShopId { get; private set; }
    public Guid ContactId { get; private set; }
    public Guid InstallmentId { get; private set; }
    public ReminderChannel Channel { get; private set; }
    public string Stage { get; private set; } = string.Empty;
    public string MessageText { get; private set; } = string.Empty;
    public OutboundReminderStatus Status { get; private set; } = OutboundReminderStatus.Queued;
    public DateTime QueuedAt { get; private set; }
    public DateTime? SentAt { get; private set; }
    public string? SkipReason { get; private set; }

    /// <summary>معرف الرسالة عند مزود الإرسال (WhatsApp Cloud API wamid) لربط الـ Webhook بالتذكير.</summary>
    public string? ProviderMessageId { get; private set; }
    public DateTime? DeliveredAt { get; private set; }
    public DateTime? RepliedAt { get; private set; }

    /// <summary>سبب فشل الإرسال (كود/وصف مختصر من المزود، من غير أي أسرار).</summary>
    public string? FailureReason { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    // Navigation properties
    public User? Owner { get; private set; }
    public Shop? Shop { get; private set; }
    public Contact? Contact { get; private set; }
    public Installment? Installment { get; private set; }

    private OutboundReminder() { } // Required for EF Core

    public static OutboundReminder Create(
        Guid ownerUserId,
        Guid shopId,
        Guid contactId,
        Guid installmentId,
        ReminderChannel channel,
        string stage,
        string messageText)
    {
        if (ownerUserId == Guid.Empty)
            throw new DomainException("معرف المستخدم غير صالح");

        if (shopId == Guid.Empty)
            throw new DomainException("معرف المحل غير صالح");

        if (contactId == Guid.Empty)
            throw new DomainException("معرف العميل غير صالح");

        if (installmentId == Guid.Empty)
            throw new DomainException("معرف القسط غير صالح");

        if (string.IsNullOrWhiteSpace(stage))
            throw new DomainException("مرحلة التذكير مطلوبة");

        if (stage.Trim().Length > 50)
            throw new DomainException("مرحلة التذكير تتجاوز الحد المسموح");

        if (string.IsNullOrWhiteSpace(messageText))
            throw new DomainException("نص رسالة التذكير مطلوب");

        if (messageText.Trim().Length > 1000)
            throw new DomainException("نص رسالة التذكير يتجاوز الحد المسموح");

        var now = DateTime.UtcNow;

        return new OutboundReminder
        {
            Id = Guid.NewGuid(),
            OwnerUserId = ownerUserId,
            ShopId = shopId,
            ContactId = contactId,
            InstallmentId = installmentId,
            Channel = channel,
            Stage = stage.Trim(),
            MessageText = messageText.Trim(),
            Status = OutboundReminderStatus.Queued,
            QueuedAt = now,
            SentAt = null,
            SkipReason = null,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public void MarkSent(DateTime? sentAt = null, string? providerMessageId = null)
    {
        if (Status != OutboundReminderStatus.Queued)
            throw new DomainException("لا يمكن إرسال تذكير ليس في حالة الانتظار");

        Status = OutboundReminderStatus.Sent;
        SentAt = sentAt ?? DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(providerMessageId))
        {
            var processed = providerMessageId.Trim();
            if (processed.Length > 200)
                throw new DomainException("معرف رسالة المزود يتجاوز الحد المسموح");
            ProviderMessageId = processed;
        }
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>تأكيد التسليم من Webhook المزود. الانتقال من Sent فقط، والتكرار لا يغيّر شيئاً.</summary>
    public void MarkDelivered(DateTime? deliveredAt = null)
    {
        if (Status == OutboundReminderStatus.Delivered || Status == OutboundReminderStatus.Replied)
            return;

        if (Status != OutboundReminderStatus.Sent)
            throw new DomainException("لا يمكن تأكيد تسليم تذكير لم يتم إرساله");

        Status = OutboundReminderStatus.Delivered;
        DeliveredAt = deliveredAt ?? DateTime.UtcNow;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>رد العميل على التذكير. الرد يوقف سلسلة التصعيد لهذا القسط.</summary>
    public void MarkReplied(DateTime? repliedAt = null)
    {
        if (Status == OutboundReminderStatus.Replied)
            return;

        if (Status != OutboundReminderStatus.Sent && Status != OutboundReminderStatus.Delivered)
            throw new DomainException("لا يمكن تسجيل رد على تذكير لم يتم إرساله");

        Status = OutboundReminderStatus.Replied;
        RepliedAt = repliedAt ?? DateTime.UtcNow;
        DeliveredAt ??= RepliedAt;
        UpdatedAt = DateTime.UtcNow;
    }

    public void MarkFailed(string? reason = null)
    {
        if (Status == OutboundReminderStatus.Failed)
            return;

        if (Status != OutboundReminderStatus.Queued && Status != OutboundReminderStatus.Sent)
            throw new DomainException("لا يمكن تعليم تذكير كفاشل في حالته الحالية");

        string? processedReason = null;
        if (!string.IsNullOrWhiteSpace(reason))
        {
            processedReason = reason.Trim();
            if (processedReason.Length > 500)
                processedReason = processedReason.Substring(0, 500);
        }

        Status = OutboundReminderStatus.Failed;
        FailureReason = processedReason;
        UpdatedAt = DateTime.UtcNow;
    }

    public void Skip(string? reason = null)
    {
        if (Status != OutboundReminderStatus.Queued)
            throw new DomainException("لا يمكن تخطي تذكير ليس في حالة الانتظار");

        string? processedReason = null;
        if (!string.IsNullOrWhiteSpace(reason))
        {
            processedReason = reason.Trim();
            if (processedReason.Length > 500)
                throw new DomainException("سبب التخطي يتجاوز الحد المسموح");
        }

        Status = OutboundReminderStatus.Skipped;
        SkipReason = processedReason;
        UpdatedAt = DateTime.UtcNow;
    }

    public void Cancel()
    {
        if (Status != OutboundReminderStatus.Queued)
            throw new DomainException("لا يمكن إلغاء تذكير ليس في حالة الانتظار");

        Status = OutboundReminderStatus.Cancelled;
        UpdatedAt = DateTime.UtcNow;
    }
}
