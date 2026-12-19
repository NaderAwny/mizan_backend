using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Company;
using Mizan.Application.Interfaces;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Interfaces;
using Mizan.Core.Time;

namespace Mizan.Application.Services;

/// <summary>
/// محرك شركة ميزان الخلفي: فلوز نشطة، متأخر/قادم، حارس قواعد مصر 9-21،
/// حد رسالة/يوم، opt-out، بيانات ناقصة تنبيه صاحب المحل، dedupe، موافقة وقناة مفعلة فقط،
/// وعود ومتابعة وسكوت، سجل تدقيق، ونتيجة جنيه صادقة من الموافقات.
/// </summary>
public class CompanyEngineService : ICompanyEngine
{
    private readonly ICompanyRepository _repo;
    private readonly ITelegramSender _telegram;
    private readonly IWebPushSender _webPush;
    private readonly IEmailService? _email;
    private readonly IPushNotificationService? _ownerPush;
    private readonly CompanyOptions _options;
    private readonly ILogger<CompanyEngineService> _logger;

    public CompanyEngineService(
        ICompanyRepository repo,
        ITelegramSender telegram,
        IWebPushSender webPush,
        IOptions<CompanyOptions> options,
        ILogger<CompanyEngineService> logger,
        IEmailService? email = null,
        IPushNotificationService? ownerPush = null)
    {
        _repo = repo;
        _telegram = telegram;
        _webPush = webPush;
        _options = options.Value;
        _logger = logger;
        _email = email;
        _ownerPush = ownerPush;
    }

    public async Task<CompanyRunResultDto> RunAsync(CancellationToken ct = default)
    {
        var result = new CompanyRunResultDto();
        if (!_options.EngineEnabled)
        {
            result.Note = "محرك الشركة مقفول من الإعدادات";
            return result;
        }

        var flows = await _repo.GetEnabledFlowsAsync(ct);
        foreach (var flow in flows)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await RunForOwnerAsync(flow, result, ct);
                result.OwnersProcessed++;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Company engine failed for owner {OwnerId}", flow.OwnerUserId);
            }
        }
        result.Note = flows.Count == 0 ? "لا توجد شركة مشغّلة" : "اكتمل فحص الشركة";
        return result;
    }

    private async Task RunForOwnerAsync(CompanyFlow flow, CompanyRunResultDto result, CancellationToken ct)
    {
        var ownerId = flow.OwnerUserId;
        var nowUtc = DateTime.UtcNow;
        var todayLocal = EgyptTime.TodayLocal(nowUtc);
        var nodeTypes = CompanyFlowChatLogic.NodeTypes(flow.DefinitionJson);
        var trigger = CompanyFlowChatLogic.RootString(flow.DefinitionJson, "trigger", "overdue");
        var triggerDays = CompanyFlowChatLogic.RootInt(flow.DefinitionJson, "triggerDays", 0);

        await FollowUpPromisesAsync(ownerId, todayLocal, result, ct);

        if (trigger == "weekly")
        {
            await WeeklySummaryAsync(ownerId, todayLocal, result, ct);
            return;
        }
        if (trigger == "inactive")
        {
            await ReviveInactiveAsync(ownerId, nodeTypes, todayLocal, result, ct);
            return;
        }

        // نطاق الأقساط: متأخر (حتى اليوم) أو قادم خلال أيام القالب
        var fromLocal = trigger == "before_due" ? todayLocal : todayLocal.AddDays(-365);
        var toLocal = trigger == "before_due" ? todayLocal.AddDays(Math.Max(1, triggerDays)) : todayLocal;
        var (fromUtc, _) = EgyptTime.LocalDateRangeToUtc(fromLocal, fromLocal);
        var (_, toUtc) = EgyptTime.LocalDateRangeToUtc(toLocal, toLocal);
        var installments = await _repo.GetDueInstallmentsAsync(ownerId, fromUtc, toUtc, ct);

        foreach (var installment in installments
                     .Where(i => i.Status == InstallmentStatus.Pending || i.Status == InstallmentStatus.Overdue)
                     .OrderBy(i => i.DueDate)
                     .Take(200))
        {
            await ProcessInstallmentAsync(ownerId, nodeTypes, installment, todayLocal, result, ct);
        }
        await _repo.SaveChangesAsync(ct);
    }

    private async Task ProcessInstallmentAsync(
        Guid ownerId, HashSet<string> nodeTypes, CompanyInstallmentRow installment,
        DateTime todayLocal, CompanyRunResultDto result, CancellationToken ct)
    {
        if (installment.ContactId == null)
        {
            await AlertMissingDataAsync(ownerId, installment, "القسط غير مرتبط بعميل", todayLocal, result, ct);
            return;
        }
        var contactId = installment.ContactId.Value;

        // قنوات مفعلة في الفلو فقط + موافقة ربط فعلية
        var cardSubs = nodeTypes.Contains("customer_card")
            ? await _repo.PushSubscriptionsForContactAsync(ownerId, contactId, ct)
            : Array.Empty<(CustomerCardLink, CustomerCardPushSubscription)>();
        var telegramLink = nodeTypes.Contains("telegram")
            ? await _repo.GetTelegramLinkAsync(ownerId, contactId, ct)
            : null;
        var canEmail = nodeTypes.Contains("gmail_notify") &&
                       !string.IsNullOrWhiteSpace(installment.ContactEmail) && _email != null;

        var hasConsent = cardSubs.Any(s => s.Link.CanReceive) ||
                         (telegramLink?.IsLinked ?? false) || canEmail;
        var hasChannel = cardSubs.Count > 0 || telegramLink != null || canEmail;
        var optedOut = (telegramLink?.OptedOutAt != null) &&
                       !cardSubs.Any(s => s.Link.CanReceive) && !canEmail;
        var missingData = string.IsNullOrWhiteSpace(installment.PhoneNumber) &&
                          string.IsNullOrWhiteSpace(installment.ContactEmail) &&
                          cardSubs.Count == 0 && telegramLink == null;

        var (dayFromUtc, dayToUtc) = EgyptTime.LocalDateRangeToUtc(todayLocal, todayLocal);
        var messagesToday = await _repo.CountMessagesAsync(ownerId, contactId, dayFromUtc, dayToUtc, ct);

        var decision = CompanyGuardrails.Evaluate(
            DateTime.UtcNow, _options.WorkStartHour, _options.WorkEndHour,
            optedOut, hasConsent, hasChannel, messagesToday,
            _options.MaxMessagesPerCustomerPerDay, missingData);

        if (!decision.Allowed)
        {
            result.MessagesSkipped++;
            if (missingData || !hasConsent)
                await AlertMissingDataAsync(ownerId, installment, decision.Reason, todayLocal, result, ct);
            return;
        }

        var dedupeKey = $"msg:{installment.InstallmentId}:{todayLocal:yyyy-MM-dd}";
        if (await _repo.ActivityExistsAsync(ownerId, dedupeKey, ct))
        {
            result.MessagesSkipped++;
            return;
        }

        var dueLocal = EgyptTime.ToLocalDate(installment.DueDate);
        var overdueDays = (todayLocal - dueLocal).Days;
        var message = overdueDays > 0
            ? $"أهلًا {installment.CustomerName}، بنفكرك إن قسطك {installment.Amount:0.##} جنيه كان ميعاده {dueLocal:yyyy-MM-dd}. تقدر تدفع بكرة ولا عندك ظرف؟ رد بدوسة واحدة."
            : $"أهلًا {installment.CustomerName}، بنفكرك إن قسطك {installment.Amount:0.##} جنيه ميعاده {dueLocal:yyyy-MM-dd}. رد علينا: هدفع بكرة / دفعت / عندي ظرف.";

        var sentChannels = new List<string>();

        foreach (var (link, sub) in cardSubs.Where(s => s.Link.CanReceive))
        {
            if (!_webPush.Configured) break;
            var ok = await _webPush.SendAsync(sub.Endpoint, sub.P256dh, sub.Auth,
                "تذكير بقسطك", message, null, ct);
            if (ok) { sub.MarkSuccess(); sentChannels.Add("كارت العميل"); }
            else
            {
                sub.MarkFailure();
                if (sub.FailureCount >= 5) await _repo.RemovePushSubscriptionAsync(sub, ct);
            }
        }

        if (sentChannels.Count == 0 && telegramLink?.IsLinked == true && telegramLink.ChatId.HasValue)
        {
            if (await _telegram.SendAsync(telegramLink.ChatId.Value, message, ct))
                sentChannels.Add("Telegram");
        }

        if (sentChannels.Count == 0 && canEmail)
        {
            var owner = await _repo.GetOwnerAsync(ownerId, ct);
            var shopName = await _repo.GetShopNameAsync(ownerId, ct) ?? "ميزان";
            var daysUntilDue = (dueLocal - todayLocal).Days;
            var ok = await _email!.SendInstallmentReminderToContactEmailAsync(
                installment.ContactEmail!, installment.CustomerName, shopName,
                installment.Amount, dueLocal, daysUntilDue, ct);
            if (ok) sentChannels.Add("إيميل");
            _ = owner;
        }

        if (sentChannels.Count > 0)
        {
            result.MessagesSent++;
            await _repo.AddActivityAsync(CompanyActivity.Create(ownerId, "message_sent",
                "بعتنا تذكير قسط",
                $"{installment.CustomerName}: {installment.Amount:0.##} جنيه عبر {string.Join(" و", sentChannels)}.",
                contactId, installment.InstallmentId, installment.Amount, dedupeKey), ct);
        }
        else
        {
            result.MessagesSkipped++;
            await _repo.AddActivityAsync(CompanyActivity.Create(ownerId, "message_failed",
                "التذكير ما اتبعتش",
                $"{installment.CustomerName}: القنوات المفعلة غير مهيأة أو فشل الإرسال — لم ندّعِ نجاحًا.",
                contactId, installment.InstallmentId, installment.Amount,
                $"fail:{installment.InstallmentId}:{todayLocal:yyyy-MM-dd}"), ct);
        }
        await _repo.SaveChangesAsync(ct);
    }

    private async Task FollowUpPromisesAsync(Guid ownerId, DateTime todayLocal, CompanyRunResultDto result, CancellationToken ct)
    {
        foreach (var promise in await _repo.ActivePromisesAsync(ownerId, ct))
        {
            if (promise.InstallmentId.HasValue)
            {
                var row = await _repo.GetInstallmentAsync(ownerId, promise.InstallmentId.Value, ct);
                if (row?.Status == InstallmentStatus.Paid)
                {
                    promise.SetStatus("kept");
                    await _repo.AddActivityAsync(CompanyActivity.Create(ownerId, "promise_kept",
                        "وعد اتنفذ", $"{row.CustomerName} وفّى بوعده ودفع {row.Amount:0.##} جنيه.",
                        promise.ContactId, promise.InstallmentId, row.Amount), ct);
                    continue;
                }
            }
            if (promise.PromisedDate.Date < todayLocal)
            {
                promise.SetStatus("broken");
                var dedupe = $"promise-broken:{promise.Id}";
                if (!await _repo.ActivityExistsAsync(ownerId, dedupe, ct))
                {
                    await _repo.AddActivityAsync(CompanyActivity.Create(ownerId, "promise_broken",
                        "وعد ما اتنفذش", "عميل وعد وما دفعش في ميعاده — الشركة هتتابع ضمن حد الرسائل اليومي.",
                        promise.ContactId, promise.InstallmentId, null, dedupe), ct);
                    await _repo.AddNotificationAsync(Notification.CreateCompanyAlert(ownerId,
                        "وعد ما اتنفذش", "فيه وعد دفع فات ميعاده. راجع نشاط الشركة."), ct);
                    result.AlertsCreated++;
                }
            }
        }

        // سكوت: رسالة من أكثر من يومين بلا رد وقسط لسه متأخر — تنبيه صاحب المحل مرة أسبوعيًا
        var (silenceFromUtc, _) = EgyptTime.LocalDateRangeToUtc(todayLocal.AddDays(-365), todayLocal.AddDays(-365));
        var (_, silenceToUtc) = EgyptTime.LocalDateRangeToUtc(todayLocal, todayLocal);
        var overdue = await _repo.GetDueInstallmentsAsync(ownerId, silenceFromUtc, silenceToUtc, ct);
        foreach (var row in overdue
                     .Where(i => (i.Status == InstallmentStatus.Pending || i.Status == InstallmentStatus.Overdue)
                                 && i.ContactId != null)
                     .GroupBy(i => i.ContactId!.Value)
                     .Select(g => g.OrderBy(i => i.DueDate).First())
                     .Take(100))
        {
            var lastMessage = await _repo.LastMessageToContactAsync(ownerId, row.ContactId!.Value, ct);
            if (lastMessage == null || lastMessage.CreatedAt > DateTime.UtcNow.AddHours(-48)) continue;
            if (await _repo.HasReplyAfterAsync(ownerId, row.ContactId.Value, lastMessage.CreatedAt, ct)) continue;
            var dedupe = $"silence:{row.ContactId}:{todayLocal:yyyy}-{(todayLocal.DayOfYear / 7)}";
            if (await _repo.ActivityExistsAsync(ownerId, dedupe, ct)) continue;
            await _repo.AddActivityAsync(CompanyActivity.Create(ownerId, "customer_silence",
                "عميل ساكت بعد التذكير",
                $"{row.CustomerName} ما ردش على تذكير قسط {row.Amount:0.##} جنيه من أكثر من يومين.",
                row.ContactId, row.InstallmentId, row.Amount, dedupe), ct);
            await _repo.AddNotificationAsync(Notification.CreateCompanyAlert(ownerId,
                "عميل ساكت بعد التذكير",
                $"{row.CustomerName} ما ردش من أكثر من يومين على قسط {row.Amount:0.##} جنيه.",
                row.TransactionId, row.InstallmentId), ct);
            result.AlertsCreated++;
        }
        await _repo.SaveChangesAsync(ct);
    }

    private async Task WeeklySummaryAsync(Guid ownerId, DateTime todayLocal, CompanyRunResultDto result, CancellationToken ct)
    {
        var weekKey = $"weekly:{todayLocal:yyyy}-{(todayLocal.DayOfYear / 7)}";
        if (await _repo.ActivityExistsAsync(ownerId, weekKey, ct)) return;
        var stats = await _repo.GetStatsAsync(ownerId, DateTime.UtcNow, ct);
        var (fromUtc, _) = EgyptTime.LocalDateRangeToUtc(todayLocal.AddDays(-7), todayLocal.AddDays(-7));
        var (_, toUtc) = EgyptTime.LocalDateRangeToUtc(todayLocal, todayLocal);
        var (collected, count) = await _repo.CollectedAsync(ownerId, fromUtc, toUtc, ct);
        var text = $"ملخص الأسبوع: الشركة حصّلت {collected:0.##} جنيه من {count} قسط بموافقتك، " +
                   $"ولسه {stats.OverdueCount} قسط متأخر بإجمالي {stats.OverdueAmount:0.##} جنيه.";
        await _repo.AddActivityAsync(CompanyActivity.Create(ownerId, "weekly_summary",
            "ملخص أسبوعي", text, null, null, collected, weekKey), ct);
        await _repo.AddNotificationAsync(Notification.CreateCompanyAlert(ownerId, "ملخص الشركة الأسبوعي", text), ct);
        result.AlertsCreated++;
        await NotifyOwnerAsync(ownerId, "ملخص الشركة الأسبوعي", text, ct);
        await _repo.SaveChangesAsync(ct);
    }

    private async Task ReviveInactiveAsync(
        Guid ownerId, HashSet<string> nodeTypes, DateTime todayLocal, CompanyRunResultDto result, CancellationToken ct)
    {
        // رسائل الإحياء تمر بنفس الحارس عبر أقساط/قنوات؛ هنا تنبيه صاحب المحل بالعدد فقط
        // حتى لا نرسل تسويقًا دون موافقة ربط صريحة لكل عميل.
        var dedupe = $"revive:{todayLocal:yyyy-MM-dd}";
        if (await _repo.ActivityExistsAsync(ownerId, dedupe, ct)) return;
        var stats = await _repo.GetStatsAsync(ownerId, DateTime.UtcNow, ct);
        if (stats.InactiveContactsCount == 0) return;
        await _repo.AddActivityAsync(CompanyActivity.Create(ownerId, "revive_suggestion",
            "عملاء نايمين",
            $"{stats.InactiveContactsCount} عميل ما اشتراش من أكثر من 60 يوم. الإرسال لهم يحتاج كارت/Telegram مرتبط بموافقتهم.",
            null, null, null, dedupe), ct);
        result.AlertsCreated++;
        await _repo.SaveChangesAsync(ct);
        _ = nodeTypes;
    }

    private async Task AlertMissingDataAsync(
        Guid ownerId, CompanyInstallmentRow installment, string reason,
        DateTime todayLocal, CompanyRunResultDto result, CancellationToken ct)
    {
        var dedupe = $"missing:{installment.InstallmentId}:{todayLocal:yyyy-MM-dd}";
        if (await _repo.ActivityExistsAsync(ownerId, dedupe, ct)) return;
        await _repo.AddActivityAsync(CompanyActivity.Create(ownerId, "missing_data",
            "بيانات ناقصة — ما بعتنا",
            $"{installment.CustomerName}: {reason}. كمّل موبايل/إيميل أو اعمل كارت عميل QR.",
            installment.ContactId, installment.InstallmentId, installment.Amount, dedupe), ct);
        await _repo.AddNotificationAsync(Notification.CreateCompanyAlert(ownerId,
            "بيانات عميل ناقصة",
            $"{installment.CustomerName} عنده قسط {installment.Amount:0.##} جنيه وبيانات التواصل ناقصة.",
            installment.TransactionId, installment.InstallmentId), ct);
        result.AlertsCreated++;
        await _repo.SaveChangesAsync(ct);
    }

    private async Task NotifyOwnerAsync(Guid ownerId, string title, string body, CancellationToken ct)
    {
        if (_ownerPush == null) return;
        try
        {
            await _ownerPush.SendToUserAsync(ownerId,
                new PushMessage(title, body, new Dictionary<string, string> { ["type"] = "company" }), ct);
        }
        catch { /* إشعار التطبيق محفوظ */ }
    }
}
