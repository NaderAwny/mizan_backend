using Microsoft.Extensions.Logging;
using Mizan.Application.DTOs.Reminders;
using Mizan.Application.Interfaces;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Interfaces;
using Mizan.Core.Text;
using Mizan.Core.Time;

namespace Mizan.Application.Services;

public class MorningBriefingService : IMorningBriefingService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IReminderQueueService _reminderQueueService;
    private readonly IPushNotificationService _pushService;
    private readonly ILogger<MorningBriefingService> _logger;
    private readonly IAnomalyDetectionService? _anomalyDetectionService;

    public MorningBriefingService(
        IUnitOfWork unitOfWork,
        IReminderQueueService reminderQueueService,
        IPushNotificationService pushService,
        ILogger<MorningBriefingService> logger,
        IAnomalyDetectionService? anomalyDetectionService = null)
    {
        _unitOfWork = unitOfWork;
        _reminderQueueService = reminderQueueService;
        _pushService = pushService;
        _logger = logger;
        _anomalyDetectionService = anomalyDetectionService;
    }

    public async Task<int> SendDailyBriefingsAsync(CancellationToken cancellationToken = default)
    {
        var today = EgyptTime.TodayLocal();
        var (todayStartUtc, _) = EgyptTime.LocalDateRangeToUtc(today, today);
        var (yesterdayStartUtc, yesterdayEndUtcExclusive) =
            EgyptTime.LocalDateRangeToUtc(today.AddDays(-1), today.AddDays(-1));

        var users = await _unitOfWork.Users.GetAllAsync(cancellationToken);
        int sentCount = 0;

        foreach (var user in users.Where(u => u.IsActive))
        {
            try
            {
                // مرة واحدة في اليوم لكل مالك: إشعار ملخص الصبح نفسه هو علامة الإرسال.
                bool alreadySent = await _unitOfWork.Notifications.ExistsByTypeSinceAsync(
                    user.Id, NotificationType.MorningBriefing, todayStartUtc, cancellationToken);
                if (alreadySent)
                    continue;

                var queue = await _reminderQueueService.GetTodayQueueAsync(user.Id, cancellationToken);

                var collectedYesterday = await _unitOfWork.Installments.GetPaidByPaidRangeAsync(
                    yesterdayStartUtc, yesterdayEndUtcExclusive, user.Id, cancellationToken);

                // كشف شذوذ بسيط (Sprint 4): سطرين كحد أقصى، ومرة واحدة في اليوم
                // لأن علامة إشعار ملخص الصبح نفسها تمنع التكرار.
                var anomalies = _anomalyDetectionService == null
                    ? new List<AnomalyResponse>()
                    : (await _anomalyDetectionService.GetAnomaliesAsync(user.Id, cancellationToken))
                        .Take(2)
                        .ToList();

                if (queue.TotalCount == 0 && collectedYesterday.Count == 0 && anomalies.Count == 0)
                    continue;

                var (title, message) = BuildBriefing(
                    queue.Items,
                    collectedYesterday.Sum(i => i.Amount),
                    anomalies,
                    today);

                var notification = Notification.CreateMorningBriefing(user.Id, message, title);
                await _unitOfWork.Notifications.AddAsync(notification, cancellationToken);
                await _unitOfWork.SaveChangesAsync(cancellationToken);

                var pushData = new Dictionary<string, string>
                {
                    ["screen"] = "reminders",
                    ["type"] = "morning_briefing"
                };
                await _pushService.SendToUserAsync(
                    user.Id,
                    new PushMessage(notification.Title, notification.Message, pushData, "morning_briefing"),
                    cancellationToken);

                sentCount++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "فشل إرسال ملخص الصبح للمستخدم {UserId}", user.Id);
            }
        }

        return sentCount;
    }

    /// <summary>
    /// صياغة ملخص الصبح من بيانات القائمة والتحصيل والتنبيهات بس:
    /// العنوان بإجمالي تحصيل النهاردة، والمتن يبدأ بأهم اسم يبدأ بيه،
    /// ثم المتأخر الأهم، وعدد رسائل واتساب الجاهزة كخطوة جاية واحدة.
    /// </summary>
    public static (string Title, string Message) BuildBriefing(
        IReadOnlyList<ReminderQueueItemResponse> queueItems,
        decimal collectedYesterdayAmount,
        IReadOnlyList<AnomalyResponse> anomalies,
        DateTime todayLocal)
    {
        var dueToday = queueItems.Where(i => i.Stage == ReminderQueueService.StageDueToday).ToList();
        var overdue = queueItems
            .Where(i => i.Stage == ReminderQueueService.StageOverdue
                     || i.Stage == ReminderQueueService.StageEscalated)
            .ToList();
        var upcoming = queueItems
            .Where(i => i.Stage == ReminderQueueService.StageUpcoming)
            .OrderBy(i => i.DueDate)
            .ToList();

        decimal dueTodayTotal = dueToday.Sum(i => i.Amount);
        decimal overdueTotal = overdue.Sum(i => i.Amount);
        var mostOverdue = overdue
            .OrderByDescending(i => i.DaysOverdue)
            .ThenByDescending(i => i.Amount)
            .FirstOrDefault();

        string title;
        if (dueToday.Count > 0)
            title = $"النهاردة عندك {NotificationText.Money(dueTodayTotal)} تحصيل";
        else if (overdue.Count > 0)
            title = $"مفيش تحصيل النهاردة، وعندك {NotificationText.Money(overdueTotal)} متأخرة";
        else if (upcoming.Count > 0)
            title = "مفيش تحصيل النهاردة";
        else if (collectedYesterdayAmount > 0)
            title = $"امبارح حصّلت {NotificationText.Money(collectedYesterdayAmount)}، والنهاردة مفيش تحصيل";
        else
            title = anomalies.Count > 0 ? anomalies[0].Title : "ملخص ميزان الصباحي";

        var sentences = new List<string>();

        if (dueToday.Count > 0)
        {
            var first = dueToday.OrderByDescending(i => i.Amount).First();
            sentences.Add(dueToday.Count == 1
                ? $"ابدأ بـ{first.ContactName}، قسطه {NotificationText.Money(first.Amount)} مستحق النهاردة."
                : $"ابدأ بـ{first.ContactName} ({NotificationText.Money(first.Amount)})، ولسه عندك " +
                  $"{NotificationText.Counted(dueToday.Count - 1, "قسط واحد", "قسطين", "أقساط", "قسط")} مستحق النهاردة.");
        }
        else if (upcoming.Count > 0 && overdue.Count == 0)
        {
            var next = upcoming[0];
            var nextDueLocal = EgyptTime.ToLocalDate(next.DueDate);
            int daysUntil = (nextDueLocal - todayLocal.Date).Days;
            sentences.Add(
                $"أقرب قسط جاي {next.ContactName} {NotificationText.Money(next.Amount)} " +
                $"{NotificationText.InDays(daysUntil)} ({NotificationText.ArabicDate(nextDueLocal, todayLocal)}).");
        }

        if (mostOverdue != null)
        {
            sentences.Add(
                $"المتأخر الأهم {mostOverdue.ContactName}: {NotificationText.Money(mostOverdue.Amount)} " +
                $"متأخر {NotificationText.Days(mostOverdue.DaysOverdue)}.");
        }

        if (collectedYesterdayAmount > 0 && dueToday.Count > 0)
            sentences.Add($"امبارح اتحصّل {NotificationText.Money(collectedYesterdayAmount)}.");

        if (queueItems.Count > 0)
        {
            sentences.Add(
                $"عندك {NotificationText.Counted(queueItems.Count, "رسالة واتساب واحدة جاهزة", "رسالتين واتساب جاهزين", "رسائل واتساب جاهزة", "رسالة واتساب جاهزة")} " +
                "للإرسال من قائمة تذكيرات النهاردة.");
        }

        foreach (var anomaly in anomalies)
            sentences.Add($"تنبيه: {anomaly.Message}");

        if (sentences.Count == 0)
            sentences.Add("مفيش أقساط مستحقة النهاردة ولا متأخرات محتاجة متابعة.");

        return (title, string.Join(" ", sentences));
    }
}
