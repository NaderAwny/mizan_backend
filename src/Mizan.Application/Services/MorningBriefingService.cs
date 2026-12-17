using Microsoft.Extensions.Logging;
using Mizan.Application.Interfaces;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Interfaces;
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

                var dueToday = queue.Items.Where(i => i.Stage == ReminderQueueService.StageDueToday).ToList();
                var overdue = queue.Items
                    .Where(i => i.Stage == ReminderQueueService.StageOverdue
                             || i.Stage == ReminderQueueService.StageEscalated)
                    .ToList();

                var collectedYesterday = await _unitOfWork.Installments.GetPaidByPaidRangeAsync(
                    yesterdayStartUtc, yesterdayEndUtcExclusive, user.Id, cancellationToken);

                // كشف شذوذ بسيط (Sprint 4): سطرين كحد أقصى، ومرة واحدة في اليوم
                // لأن علامة إشعار ملخص الصبح نفسها تمنع التكرار.
                var anomalies = _anomalyDetectionService == null
                    ? new List<DTOs.Reminders.AnomalyResponse>()
                    : (await _anomalyDetectionService.GetAnomaliesAsync(user.Id, cancellationToken))
                        .Take(2)
                        .ToList();

                if (queue.TotalCount == 0 && collectedYesterday.Count == 0 && anomalies.Count == 0)
                    continue;

                string message =
                    $"النهاردة ليك {dueToday.Count} قسط مستحق بـ {dueToday.Sum(i => i.Amount):G29} جنيه، " +
                    $"ومتأخر {overdue.Count} قسط بـ {overdue.Sum(i => i.Amount):G29} جنيه. " +
                    $"امبارح اتحصّل {collectedYesterday.Sum(i => i.Amount):G29} جنيه. " +
                    $"عندك {queue.TotalCount} رسالة واتساب جاهزة للإرسال.";

                foreach (var anomaly in anomalies)
                    message += $" تنبيه: {anomaly.Message}";

                var notification = Notification.CreateMorningBriefing(user.Id, message);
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
}
