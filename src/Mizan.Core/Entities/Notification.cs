using Mizan.Core.Enums;
using Mizan.Core.Exceptions;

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

        string formattedAmount = amount.ToString("G29"); // Clean decimal format without trailing zeros

        if (daysUntilDue > 0)
        {
            title = "تذكير بقسط مستحق قريباً";
            string dayText = daysUntilDue == 1 ? "يوم واحد" : daysUntilDue == 2 ? "يومين" : $"{daysUntilDue} أيام";
            message = $"قسط بقيمة {formattedAmount} مستحق خلال {dayText} للطرف {contactName} (تاريخ الاستحقاق: {dueDate:yyyy-MM-dd})";
        }
        else if (daysUntilDue < 0)
        {
            int n = Math.Abs(daysUntilDue);
            title = "قسط متأخر";
            string dayText = n == 1 ? "يوم واحد" : n == 2 ? "يومين" : $"{n} أيام";
            message = $"قسط بقيمة {formattedAmount} متأخر منذ {dayText} للطرف {contactName} (تاريخ الاستحقاق: {dueDate:yyyy-MM-dd})";
        }
        else
        {
            title = "تذكير بقسط مستحق اليوم";
            message = $"قسط بقيمة {formattedAmount} مستحق اليوم للطرف {contactName}";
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

        string formattedSales = totalSales.ToString("G29");
        string formattedPurchases = totalPurchases.ToString("G29");

        string title = $"التقرير الدوري #{batchNumber} جاهز";
        string message = $"تم إصدار التقرير الدوري للدفعة #{batchNumber} ({transactionCount} عمليات: مبيعات {formattedSales}، مشتريات {formattedPurchases}). يمكنك تحميل التقرير ومراجعته الآن.";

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

        var daysLabel = dueDate.Date == DateTime.UtcNow.Date
            ? "اليوم"
            : $"في {dueDate:yyyy/MM/dd}";

        return new Notification
        {
            Id = Guid.NewGuid(),
            OwnerUserId = ownerUserId,
            Type = NotificationType.InstallmentReminderToContact,
            Title = "تذكير بموعد القسط",
            Message = $"خلي بالك، {shopOwnerName} هيجي يحصّل منك قسط بقيمة {amount:N2} جنيه {daysLabel}.",
            TransactionId = transactionId,
            InstallmentId = installmentId,
            PeriodicReportId = null,
            IsRead = false,
            CreatedAt = DateTime.UtcNow
        };
    }

    public static Notification CreateMorningBriefing(
        Guid ownerUserId,
        string message)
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
            Title = "ملخص ميزان الصباحي",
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
        string replyText)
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
            Title = "رد على تذكير واتساب",
            Message = $"{contactName} رد على تذكير القسط: \"{processedReply}\". راجع وسجّل الدفع يدوياً لو تم فعلاً.",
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
