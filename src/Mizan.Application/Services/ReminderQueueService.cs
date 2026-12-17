using Mizan.Application.DTOs.Reminders;
using Mizan.Application.Interfaces;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Exceptions;
using Mizan.Core.Interfaces;
using Mizan.Core.Text;
using Mizan.Core.Time;

namespace Mizan.Application.Services;

public class ReminderQueueService : IReminderQueueService
{
    // يمنع توليد القائمة مرتين في نفس اللحظة لنفس الطلبات المتزامنة (نفس نمط ReminderScanner).
    private static readonly SemaphoreSlim QueueLock = new(1, 1);

    public const string StageUpcoming = "upcoming";
    public const string StageDueToday = "due_today";
    public const string StageOverdue = "overdue";
    public const string StageEscalated = "escalated";

    private readonly IUnitOfWork _unitOfWork;

    public ReminderQueueService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<TodayReminderQueueResponse> GetTodayQueueAsync(
        Guid ownerUserId,
        CancellationToken cancellationToken = default)
    {
        await QueueLock.WaitAsync(cancellationToken);
        try
        {
            return await GenerateTodayQueueAsync(ownerUserId, cancellationToken);
        }
        finally
        {
            QueueLock.Release();
        }
    }

    private async Task<TodayReminderQueueResponse> GenerateTodayQueueAsync(
        Guid ownerUserId,
        CancellationToken cancellationToken)
    {
        var today = EgyptTime.TodayLocal();
        bool changed = false;

        // 1) إلغاء أي تذكير منتظر لقسط اتدفع/اتلغى أو عميل من غير رقم تليفون.
        var queued = await _unitOfWork.OutboundReminders.GetQueuedByOwnerAsync(ownerUserId, cancellationToken);
        foreach (var reminder in queued)
        {
            var installment = reminder.Installment;
            if (installment == null
                || installment.Status != InstallmentStatus.Pending
                || installment.Transaction == null
                || !installment.Transaction.IsActive
                || reminder.Contact == null
                || string.IsNullOrWhiteSpace(reminder.Contact.PhoneNumber))
            {
                reminder.Cancel();
                changed = true;
            }
        }

        // 2) الأقساط المستحقة خلال 3 أيام أو المتأخرة (Pending فقط).
        var (_, endUtcExclusive) = EgyptTime.LocalDateRangeToUtc(today, today.AddDays(3));
        var installments = await _unitOfWork.Installments.GetPendingByDueRangeAsync(
            DateTime.MinValue, endUtcExclusive, ownerUserId, cancellationToken);

        var eligible = installments
            .Where(i => i.Transaction?.Contact != null
                     && !string.IsNullOrWhiteSpace(i.Transaction.Contact.PhoneNumber))
            .ToList();

        if (eligible.Count > 0)
        {
            var installmentIds = eligible.Select(i => i.Id).ToList();
            var existing = await _unitOfWork.OutboundReminders.GetByInstallmentIdsAsync(
                installmentIds, ReminderChannel.WhatsAppManual, cancellationToken);

            var existingKeys = existing
                .Select(r => (r.InstallmentId, r.Stage))
                .ToHashSet();

            foreach (var installment in eligible)
            {
                var transaction = installment.Transaction!;
                var contact = transaction.Contact!;
                var dueDateLocal = EgyptTime.ToLocalDate(installment.DueDate);
                var daysUntilDue = (dueDateLocal - today).Days;
                var stage = StageFor(daysUntilDue);

                // تذكير منتظر من مرحلة قديمة (مثلاً upcoming وبقى due_today) يتلغي
                // عشان القائمة ما تعرضش رسالتين لنفس القسط.
                foreach (var stale in existing.Where(r =>
                             r.InstallmentId == installment.Id
                             && r.Status == OutboundReminderStatus.Queued
                             && r.Stage != stage))
                {
                    stale.Cancel();
                    changed = true;
                }

                if (existingKeys.Contains((installment.Id, stage)))
                    continue;

                var reminder = OutboundReminder.Create(
                    ownerUserId: transaction.OwnerUserId,
                    shopId: transaction.ShopId,
                    contactId: contact.Id,
                    installmentId: installment.Id,
                    channel: ReminderChannel.WhatsAppManual,
                    stage: stage,
                    messageText: BuildMessage(contact.Name, installment.Amount, dueDateLocal, stage));

                await _unitOfWork.OutboundReminders.AddAsync(reminder, cancellationToken);
                existingKeys.Add((installment.Id, stage));
                changed = true;
            }
        }

        if (changed)
            await _unitOfWork.SaveChangesAsync(cancellationToken);

        var items = (await _unitOfWork.OutboundReminders.GetQueuedByOwnerAsync(ownerUserId, cancellationToken))
            .Where(r => r.Contact != null
                     && !string.IsNullOrWhiteSpace(r.Contact.PhoneNumber)
                     && r.Installment != null)
            .Select(r => MapToResponse(r, today))
            .ToList();

        return new TodayReminderQueueResponse
        {
            Items = items,
            TotalCount = items.Count,
            Date = today
        };
    }

    public async Task<ReminderActionResponse> MarkSentAsync(
        Guid ownerUserId,
        Guid reminderId,
        CancellationToken cancellationToken = default)
    {
        var reminder = await _unitOfWork.OutboundReminders.GetByIdAsync(reminderId, ownerUserId, cancellationToken);
        if (reminder == null)
            throw new NotFoundException("التذكير غير موجود");

        reminder.MarkSent();
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return new ReminderActionResponse
        {
            Id = reminder.Id,
            Status = reminder.Status,
            SentAt = reminder.SentAt
        };
    }

    public async Task<ReminderActionResponse> SkipAsync(
        Guid ownerUserId,
        Guid reminderId,
        string? reason,
        CancellationToken cancellationToken = default)
    {
        var reminder = await _unitOfWork.OutboundReminders.GetByIdAsync(reminderId, ownerUserId, cancellationToken);
        if (reminder == null)
            throw new NotFoundException("التذكير غير موجود");

        reminder.Skip(reason);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return new ReminderActionResponse
        {
            Id = reminder.Id,
            Status = reminder.Status,
            SentAt = reminder.SentAt
        };
    }

    public static string StageFor(int daysUntilDue)
    {
        if (daysUntilDue > 0)
            return StageUpcoming;
        if (daysUntilDue == 0)
            return StageDueToday;
        if (daysUntilDue >= -6)
            return StageOverdue;
        return StageEscalated;
    }

    /// <summary>
    /// نص رسالة التذكير للعميل لكل مرحلة — يُستخدم في القناة اليدوية والتلقائية بنفس الصيغة.
    /// محترمة ومن غير تهديد أو تسويق (Utility): مبلغ منسق، تاريخ عربي،
    /// خطوة دفع واضحة، وطلب تأكيد الدفع بعد السداد.
    /// </summary>
    public static string BuildMessage(string contactName, decimal amount, DateTime dueDateLocal, string stage)
    {
        string money = NotificationText.Money(amount);
        string dueArabic = NotificationText.ArabicDate(dueDateLocal);
        int daysUntilDue = (dueDateLocal.Date - EgyptTime.TodayLocal()).Days;
        int overdueDays = Math.Abs(Math.Min(daysUntilDue, 0));

        return stage switch
        {
            StageUpcoming =>
                $"أهلاً {contactName}، بنفكرك إن قسطك {money} مستحق {NotificationText.InDays(daysUntilDue)} ({dueArabic}). " +
                "تقدر تدفع كاش أو تحويل، وبعد الدفع ابعتلنا تأكيد هنا عشان نسجله. شكراً ليك.",
            StageDueToday =>
                $"أهلاً {contactName}، قسطك {money} مستحق النهاردة ({dueArabic}). " +
                "تقدر تدفع كاش أو تحويل، وبعد الدفع ابعتلنا تأكيد هنا عشان نسجله. شكراً ليك.",
            StageOverdue =>
                $"أهلاً {contactName}، قسطك {money} كان مستحق {dueArabic}" +
                (overdueDays > 0 ? $" ومتأخر {NotificationText.Days(overdueDays)}" : string.Empty) +
                " ولسه ظاهر عندنا إنه ما اتدفعش. لو دفعت خلاص ابعتلنا تأكيد الدفع، ولو لسه ياريت تسدده كاش أو تحويل في أقرب وقت، ولو فيه أي ظرف كلمنا نرتبها مع بعض.",
            _ =>
                $"أهلاً {contactName}، قسطك {money} كان مستحق {dueArabic}" +
                (overdueDays > 0 ? $" ومتأخر {NotificationText.Days(overdueDays)}" : string.Empty) +
                ". لو دفعت خلاص ابعتلنا تأكيد الدفع عشان نحدّث حسابك، ولو لسه ياريت تتواصل معانا النهاردة عشان نرتب السداد بما يناسبك."
        };
    }

    private static ReminderQueueItemResponse MapToResponse(OutboundReminder reminder, DateTime todayLocal)
    {
        var contact = reminder.Contact!;
        var installment = reminder.Installment!;
        var phoneNumber = contact.PhoneNumber!;
        var dueDateLocal = EgyptTime.ToLocalDate(installment.DueDate);

        // النص يتولد من جديد عند العرض عشان أي تذكير منتظر من قبل
        // ياخد الصياغة والمبلغ والتاريخ الحاليين بدل نص قديم محفوظ.
        var messageText = BuildMessage(contact.Name, installment.Amount, dueDateLocal, reminder.Stage);

        return new ReminderQueueItemResponse
        {
            Id = reminder.Id,
            ContactId = reminder.ContactId,
            ContactName = contact.Name,
            PhoneNumber = phoneNumber,
            WhatsAppOptIn = contact.WhatsAppOptIn,
            InstallmentId = reminder.InstallmentId,
            Amount = installment.Amount,
            DueDate = installment.DueDate,
            DaysOverdue = Math.Max(0, (todayLocal - dueDateLocal).Days),
            Stage = reminder.Stage,
            Channel = reminder.Channel,
            Status = reminder.Status,
            MessageText = messageText,
            WhatsAppUrl = BuildWhatsAppUrl(phoneNumber, messageText),
            QueuedAt = DateTime.SpecifyKind(reminder.QueuedAt, DateTimeKind.Utc)
        };
    }

    /// <summary>تحويل رقم الهاتف لصيغة دولية بأرقام فقط (20... لمصر) لروابط wa.me وWhatsApp API.</summary>
    public static string NormalizePhoneForWhatsApp(string phoneNumber)
    {
        var digits = new string(phoneNumber.Where(char.IsDigit).ToArray());

        // wa.me وWhatsApp API يحتاجوا رقم دولي: 0020... أو 01... (مصري محلي) يتحولوا لصيغة 20...
        if (digits.StartsWith("00"))
            digits = digits.Substring(2);
        else if (digits.StartsWith("0"))
            digits = "20" + digits.Substring(1);

        return digits;
    }

    private static string BuildWhatsAppUrl(string phoneNumber, string messageText)
    {
        var digits = NormalizePhoneForWhatsApp(phoneNumber);
        return $"https://wa.me/{digits}?text={Uri.EscapeDataString(messageText)}";
    }
}
