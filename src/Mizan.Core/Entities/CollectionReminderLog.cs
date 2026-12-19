using Mizan.Core.Enums;
using Mizan.Core.Exceptions;

namespace Mizan.Core.Entities;

/// <summary>
/// سجل محاولة إرسال تذكير تحصيل لعميل: القناة، الحالة، وسبب المنع لو
/// التحقق فشل. كل محاولة (متبعتة/فشلت/اتمنعت) ليها صف — المعاينة بس
/// هي اللي مش بتتسجل. ده إثبات وكيل التحصيل قدام صاحب المحل.
/// </summary>
public class CollectionReminderLog
{
    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public Guid ContactId { get; private set; }
    public Guid? InstallmentId { get; private set; }
    public ReminderChannel Channel { get; private set; }
    public ReminderSendStatus Status { get; private set; }

    /// <summary>كود سبب المنع/الفشل (missing_phone, telegram_not_linked, ...) أو null لو اتبعت.</summary>
    public string? BlockReason { get; private set; }

    /// <summary>نص الرسالة اللي اتبعتت/كانت هتتبعت (للتدقيق)، مقصوص لحد 1000 حرف.</summary>
    public string? MessageText { get; private set; }

    public decimal? Amount { get; private set; }
    public DateTime? DueDate { get; private set; }

    /// <summary>وضع التشغيل وقت المحاولة: assistant | autopilot.</summary>
    public string Mode { get; private set; } = "assistant";

    /// <summary>true لو صاحب المحل أكّد الإرسال بنفسه (وضع المساعد).</summary>
    public bool ConfirmedByOwner { get; private set; }

    public DateTime CreatedAt { get; private set; }

    public User? Owner { get; private set; }
    public Contact? Contact { get; private set; }
    public Installment? Installment { get; private set; }

    private CollectionReminderLog() { } // Required for EF Core

    public static CollectionReminderLog Create(
        Guid ownerUserId,
        Guid contactId,
        Guid? installmentId,
        ReminderChannel channel,
        ReminderSendStatus status,
        string? blockReason,
        string? messageText,
        decimal? amount,
        DateTime? dueDate,
        string mode,
        bool confirmedByOwner)
    {
        if (ownerUserId == Guid.Empty)
            throw new DomainException("معرف المستخدم غير صالح");

        if (contactId == Guid.Empty)
            throw new DomainException("معرف العميل غير صالح");

        var message = string.IsNullOrWhiteSpace(messageText) ? null : messageText.Trim();
        if (message is { Length: > 1000 })
            message = message[..1000];

        return new CollectionReminderLog
        {
            Id = Guid.NewGuid(),
            OwnerUserId = ownerUserId,
            ContactId = contactId,
            InstallmentId = installmentId,
            Channel = channel,
            Status = status,
            BlockReason = string.IsNullOrWhiteSpace(blockReason) ? null : blockReason.Trim(),
            MessageText = message,
            Amount = amount,
            DueDate = dueDate,
            Mode = string.IsNullOrWhiteSpace(mode) ? "assistant" : mode.Trim().ToLowerInvariant(),
            ConfirmedByOwner = confirmedByOwner,
            CreatedAt = DateTime.UtcNow
        };
    }
}
