using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.WhatsApp;
using Mizan.Application.Interfaces;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Interfaces;
using Mizan.Core.Time;

namespace Mizan.Application.Services;

/// <summary>
/// إرسال تذكيرات أقساط تلقائياً عبر WhatsApp Cloud API الرسمي (Sprint 4).
/// مقفل افتراضياً: لا توليد ولا إرسال من غير Enabled وإعدادات كاملة،
/// ولا رسالة لأي عميل من غير WhatsAppOptIn صريح. السلوك اليدوي المجاني
/// (قائمة wa.me) لا يتغير إطلاقاً بوجود هذه الخدمة.
/// </summary>
public class WhatsAppAutoReminderService : IWhatsAppAutoReminderService
{
    private static readonly SemaphoreSlim SendLock = new(1, 1);

    private readonly IUnitOfWork _unitOfWork;
    private readonly IWhatsAppSender _sender;
    private readonly WhatsAppApiOptions _options;
    private readonly ILogger<WhatsAppAutoReminderService> _logger;

    public WhatsAppAutoReminderService(
        IUnitOfWork unitOfWork,
        IWhatsAppSender sender,
        IOptions<WhatsAppApiOptions> options,
        ILogger<WhatsAppAutoReminderService> logger)
    {
        _unitOfWork = unitOfWork;
        _sender = sender;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<int> SendDueRemindersAsync(CancellationToken cancellationToken = default)
    {
        if (!_options.IsConfigured || !_sender.IsConfigured)
        {
            _logger.LogDebug("WhatsApp auto reminders skipped: disabled or not fully configured.");
            return 0;
        }

        await SendLock.WaitAsync(cancellationToken);
        try
        {
            var users = await _unitOfWork.Users.GetAllAsync(cancellationToken);
            int totalSent = 0;

            foreach (var user in users.Where(u => u.IsActive))
            {
                try
                {
                    totalSent += await SendForOwnerAsync(user.Id, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "فشل إرسال تذكيرات واتساب التلقائية للمستخدم {UserId}", user.Id);
                }
            }

            return totalSent;
        }
        finally
        {
            SendLock.Release();
        }
    }

    private async Task<int> SendForOwnerAsync(Guid ownerUserId, CancellationToken cancellationToken)
    {
        var today = EgyptTime.TodayLocal();
        var (todayStartUtc, tomorrowStartUtc) = EgyptTime.LocalDateRangeToUtc(today, today);

        // السقف اليومي لكل مالك بتوقيت مصر — يشمل ما أُرسل وسُلّم ورُدّ عليه اليوم.
        var sentSinceToday = await _unitOfWork.OutboundReminders.GetSentByOwnerSinceAsync(
            ownerUserId, todayStartUtc, cancellationToken);
        int sentToday = sentSinceToday.Count(r =>
            r.Channel == ReminderChannel.WhatsAppApi
            && r.SentAt.HasValue
            && r.SentAt.Value < tomorrowStartUtc);

        int remaining = _options.DailyMessageCapPerOwner - sentToday;
        if (remaining <= 0)
            return 0;

        // الأقساط المرشحة: نفس نافذة القائمة اليدوية (مستحقة خلال 3 أيام أو متأخرة).
        var (_, endUtcExclusive) = EgyptTime.LocalDateRangeToUtc(today, today.AddDays(3));
        var installments = await _unitOfWork.Installments.GetPendingByDueRangeAsync(
            DateTime.MinValue, endUtcExclusive, ownerUserId, cancellationToken);
        var candidateIds = installments.Select(i => i.Id).ToList();

        var existingApi = candidateIds.Count == 0
            ? new List<OutboundReminder>()
            : (await _unitOfWork.OutboundReminders.GetByInstallmentIdsAsync(
                candidateIds, ReminderChannel.WhatsAppApi, cancellationToken)).ToList();
        var existingManual = candidateIds.Count == 0
            ? new List<OutboundReminder>()
            : (await _unitOfWork.OutboundReminders.GetByInstallmentIdsAsync(
                candidateIds, ReminderChannel.WhatsAppManual, cancellationToken)).ToList();

        // رد العميل على أي تذكير لنفس القسط يوقف سلسلة التصعيد بالكامل.
        var repliedInstallmentIds = existingApi.Concat(existingManual)
            .Where(r => r.Status == OutboundReminderStatus.Replied)
            .Select(r => r.InstallmentId)
            .ToHashSet();

        int sent = 0;
        bool changed = false;

        // 1) إرسال المنتظر من تشغيلات سابقة أولاً، مع إعادة التحقق من كل شرط.
        var queued = (await _unitOfWork.OutboundReminders.GetQueuedByOwnerAsync(ownerUserId, cancellationToken))
            .Where(r => r.Channel == ReminderChannel.WhatsAppApi)
            .ToList();

        foreach (var reminder in queued)
        {
            if (!IsStillSendable(reminder, repliedInstallmentIds))
            {
                reminder.Cancel();
                changed = true;
                continue;
            }

            if (remaining <= 0)
                continue;

            if (await TrySendAsync(reminder, cancellationToken))
            {
                sent++;
                remaining--;
            }
            // حفظ فوري بعد كل إرسال حتى لا يضيع ProviderMessageId لو توقفت العملية.
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            changed = false;
        }

        if (changed)
            await _unitOfWork.SaveChangesAsync(cancellationToken);

        if (remaining <= 0)
            return sent;

        // 2) توليد تذكيرات جديدة لعملاء موافقين صراحة فقط.
        var existingApiKeys = existingApi
            .Select(r => (r.InstallmentId, r.Stage))
            .ToHashSet();

        // لو صاحب المحل بعت يدوياً نفس المرحلة، ما نبعتش تلقائياً فوقها.
        var manualSentKeys = existingManual
            .Where(r => r.Status == OutboundReminderStatus.Sent
                     || r.Status == OutboundReminderStatus.Delivered
                     || r.Status == OutboundReminderStatus.Replied)
            .Select(r => (r.InstallmentId, r.Stage))
            .ToHashSet();

        var eligible = installments
            .Where(i => i.Transaction?.Contact != null
                     && i.Transaction.Contact.WhatsAppOptIn
                     && !string.IsNullOrWhiteSpace(i.Transaction.Contact.PhoneNumber)
                     && !repliedInstallmentIds.Contains(i.Id))
            .OrderBy(i => i.DueDate)
            .ToList();

        foreach (var installment in eligible)
        {
            if (remaining <= 0)
                break;

            var transaction = installment.Transaction!;
            var contact = transaction.Contact!;
            var dueDateLocal = EgyptTime.ToLocalDate(installment.DueDate);
            var stage = ReminderQueueService.StageFor((dueDateLocal - today).Days);

            if (existingApiKeys.Contains((installment.Id, stage))
                || manualSentKeys.Contains((installment.Id, stage)))
                continue;

            var reminder = OutboundReminder.Create(
                ownerUserId: transaction.OwnerUserId,
                shopId: transaction.ShopId,
                contactId: contact.Id,
                installmentId: installment.Id,
                channel: ReminderChannel.WhatsAppApi,
                stage: stage,
                messageText: ReminderQueueService.BuildMessage(contact.Name, installment.Amount, dueDateLocal, stage));

            // ربط التنقلات حتى يعمل الإرسال والحفظ في نفس السياق من غير استعلام إضافي.
            await _unitOfWork.OutboundReminders.AddAsync(reminder, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            // إعادة الجلب بالتنقلات (العميل والقسط) قبل الإرسال.
            var persisted = await _unitOfWork.OutboundReminders.GetByIdAsync(
                reminder.Id, ownerUserId, cancellationToken);
            if (persisted == null)
                continue;

            if (await TrySendAsync(persisted, cancellationToken))
            {
                sent++;
                remaining--;
            }
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return sent;
    }

    private static bool IsStillSendable(OutboundReminder reminder, HashSet<Guid> repliedInstallmentIds)
    {
        return reminder.Installment != null
            && reminder.Installment.Status == InstallmentStatus.Pending
            && reminder.Installment.Transaction != null
            && reminder.Installment.Transaction.IsActive
            && reminder.Contact != null
            && reminder.Contact.WhatsAppOptIn
            && !string.IsNullOrWhiteSpace(reminder.Contact.PhoneNumber)
            && !repliedInstallmentIds.Contains(reminder.InstallmentId);
    }

    private async Task<bool> TrySendAsync(OutboundReminder reminder, CancellationToken cancellationToken)
    {
        var contact = reminder.Contact!;
        var installment = reminder.Installment!;

        var result = await _sender.SendTemplateAsync(
            new WhatsAppTemplateMessage(
                ToPhoneDigits: ReminderQueueService.NormalizePhoneForWhatsApp(contact.PhoneNumber!),
                ContactName: contact.Name,
                Amount: installment.Amount,
                DueDateLocal: EgyptTime.ToLocalDate(installment.DueDate),
                Stage: reminder.Stage),
            cancellationToken);

        if (result.Success)
        {
            reminder.MarkSent(providerMessageId: result.ProviderMessageId);
            return true;
        }

        reminder.MarkFailed(result.ErrorCode);
        _logger.LogWarning(
            "WhatsApp auto reminder {ReminderId} failed: {ErrorCode}",
            reminder.Id, result.ErrorCode);
        return false;
    }
}
