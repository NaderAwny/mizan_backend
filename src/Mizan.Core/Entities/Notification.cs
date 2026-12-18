using Mizan.Core.Enums;
using Mizan.Core.Exceptions;
using Mizan.Core.Text;
using Mizan.Core.Time;

namespace Mizan.Core.Entities;

public class Notification
{
    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public NotificationType Type { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public string Message { get; private set; } = string.Empty;
    public Guid? TransactionId { get; private set; }
    public Guid? InstallmentId { get; private set; }
    public Guid? PeriodicReportId { get; private set; }
    public bool IsRead { get; private set; }
    public DateTime CreatedAt { get; private set; }

    // Navigation properties
    public User? Owner { get; private set; }
    public Transaction? Transaction { get; private set; }
    public Installment? Installment { get; private set; }
    public PeriodicReport? PeriodicReport { get; private set; }

    private Notification() { } // Required for EF Core

    public static Notification CreateInstallmentReminder(
        Guid ownerUserId,
        Guid? transactionId,
        Guid? installmentId,
        string contactName,
        decimal amount,
        DateTime dueDate,
        int daysUntilDue)
    {
        if (ownerUserId == Guid.Empty)
            throw new DomainException("معرف المستخدم غير صالح");

        string title;
        string message;

        string money = NotificationText.Money(amount);
        string dueArabic = NotificationText.ArabicDate(EgyptTime.ToLocalDate(dueDate));

        if (daysUntilDue > 0)
        {
            title = $"{contactName} عنده قسط {money} {NotificationText.InDays(daysUntilDue)}";
            message = $"الاستحقاق {dueArabic}. ابعت تذكير واتساب لـ{contactName} عشان يجهز الدفع على المعاد.";
        }
        else if (daysUntilDue < 0)
        {
            int overdueDays = Math.Abs(daysUntilDue);
            title = overdueDays == 1
                ? $"{contactName} متأخر من امبارح عن {money}"
                : $"{contactName} متأخر {NotificationText.Days(overdueDays)} عن {money}";
            message = $"كان مستحق {dueArabic} ولسه ما اتدفعش. ابعت تذكير واتساب لـ{contactName} النهاردة، ولو رد عليك سجّل اللي اتفقتوا عليه.";
        }
        else
        {
            title = $"{contactName} عنده قسط {money} النهاردة";
            message = $"الاستحقاق النهاردة {dueArabic}. ابعت تذكير واتساب لـ{contactName} من قائمة تذكيرات النهاردة، وسجّل الدفع أول ما يوصلك.";
        }

        return new Notification
        {
            Id = Guid.NewGuid(),
            OwnerUserId = ownerUserId,
            Type = NotificationType.InstallmentReminder,
            Title = title,
            Message = message,
            TransactionId = transactionId,
            InstallmentId = installmentId,
            PeriodicReportId = null,
            IsRead = false,
            CreatedAt = DateTime.UtcNow
        };
    }

    public static Notification CreatePeriodicReportReady(
        Guid ownerUserId,
        Guid periodicReportId,
        int batchNumber,
        decimal totalSales,
        decimal totalPurchases,
        int transactionCount)
    {
        if (ownerUserId == Guid.Empty)
            throw new DomainException("معرف المستخدم غير صالح");

        if (periodicReportId == Guid.Empty)
            throw new DomainException("معرف التقرير الدوري غير صالح");

        string title = $"تقريرك الدوري #{batchNumber} جاهز: مبيعات {NotificationText.Money(totalSales)}";
        string message = $"التقرير بيغطي {NotificationText.Counted(transactionCount, "عملية واحدة", "عمليتين", "عمليات", "عملية")}: " +
                         $"مبيعات {NotificationText.Money(totalSales)} ومشتريات {NotificationText.Money(totalPurchases)}. " +
                         "افتح التقرير وراجع العمليات دي وانت مطمن إنها متسجلة.";

        return new Notification
        {
            Id = Guid.NewGuid(),
            OwnerUserId = ownerUserId,
            Type = NotificationType.PeriodicReportReady,
            Title = title,
            Message = message,
            TransactionId = null,
            InstallmentId = null,
            PeriodicReportId = periodicReportId,
            IsRead = false,
            CreatedAt = DateTime.UtcNow
        };
    }

    public static Notification CreateInstallmentReminderForContact(
        Guid ownerUserId,
        Guid? transactionId,
        Guid? installmentId,
        string shopOwnerName,
        decimal amount,
        DateTime dueDate)
    {
        if (ownerUserId == Guid.Empty)
            throw new DomainException("معرف المستخدم غير صالح");

        var dueLocal = EgyptTime.ToLocalDate(dueDate);
        int daysUntilDue = (dueLocal - EgyptTime.TodayLocal()).Days;
        string money = NotificationText.Money(amount);
        string dueArabic = NotificationText.ArabicDate(dueLocal);

        string title = daysUntilDue switch
        {
            > 0 => $"قسطك لـ{shopOwnerName} {money} {NotificationText.InDays(daysUntilDue)}",
            0 => $"قسطك لـ{shopOwnerName} {money} النهاردة",
            -1 => $"قسطك لـ{shopOwnerName} {money} متأخر من امبارح",
            _ => $"قسطك لـ{shopOwnerName} {money} متأخر {NotificationText.Days(Math.Abs(daysUntilDue))}"
        };

        string message = daysUntilDue >= 0
            ? $"أهلاً بيك، ده تذكير إن قسطك مستحق {dueArabic}. لو دفعت خلاص تجاهل الرسالة، ولو لسه نسّق الدفع مع {shopOwnerName} وابعتلهم تأكيد الدفع."
            : $"أهلاً بيك، قسطك كان مستحق {dueArabic} ولسه ظاهر عندنا إنه ما اتدفعش. لو دفعت خلاص ابعت تأكيد الدفع لـ{shopOwnerName}، ولو فيه أي ظرف كلّمهم عشان ترتبوا السداد.";

        return new Notification
        {
            Id = Guid.NewGuid(),
            OwnerUserId = ownerUserId,
            Type = NotificationType.InstallmentReminderToContact,
            Title = title,
            Message = message,
            TransactionId = transactionId,
            InstallmentId = installmentId,
            PeriodicReportId = null,
            IsRead = false,
            CreatedAt = DateTime.UtcNow
        };
    }

    public static Notification CreateMorningBriefing(
        Guid ownerUserId,
        string message,
        string? title = null)
    {
        if (ownerUserId == Guid.Empty)
            throw new DomainException("معرف المستخدم غير صالح");

        if (string.IsNullOrWhiteSpace(message))
            throw new DomainException("نص ملخص الصبح مطلوب");

        return new Notification
        {
            Id = Guid.NewGuid(),
            OwnerUserId = ownerUserId,
            Type = NotificationType.MorningBriefing,
            Title = string.IsNullOrWhiteSpace(title) ? "ملخص ميزان الصباحي" : title.Trim(),
            Message = message.Trim(),
            TransactionId = null,
            InstallmentId = null,
            PeriodicReportId = null,
            IsRead = false,
            CreatedAt = DateTime.UtcNow
        };
    }

    /// <summary>تنبيه داخلي لصاحب المحل إن عميل رد على تذكير واتساب (من غير تسجيل دفع تلقائي).</summary>
    public static Notification CreateWhatsAppReply(
        Guid ownerUserId,
        Guid? transactionId,
        Guid? installmentId,
        string contactName,
        string replyText,
        decimal? amount = null,
        bool isOptOut = false)
    {
        if (ownerUserId == Guid.Empty)
            throw new DomainException("معرف المستخدم غير صالح");

        var processedReply = (replyText ?? string.Empty).Trim();
        if (processedReply.Length > 300)
            processedReply = processedReply.Substring(0, 300);

        return new Notification
        {
            Id = Guid.NewGuid(),
            OwnerUserId = ownerUserId,
            Type = NotificationType.WhatsAppReply,
            Title = isOptOut
                ? $"{contactName} طلب إيقاف رسائل واتساب"
                : amount.HasValue
                    ? $"{contactName} رد على تذكير قسط {NotificationText.Money(amount.Value)}"
                    : $"{contactName} رد على تذكير القسط",
            Message = isOptOut
                ? $"قال: \"{processedReply}\". وقفنا التذكيرات المنتظرة ليه؛ ما تبعتلوش تذكيرات واتساب تاني إلا لو هو طلب يرجعها."
                : $"قال: \"{processedReply}\". الدفع ما اتسجلش تلقائياً؛ راجع كلامه وسجّل الدفع بنفسك لو تم فعلاً.",
            TransactionId = transactionId,
            InstallmentId = installmentId,
            PeriodicReportId = null,
            IsRead = false,
            CreatedAt = DateTime.UtcNow
        };
    }

    public void MarkAsRead()
    {
        IsRead = true;
    }
}
