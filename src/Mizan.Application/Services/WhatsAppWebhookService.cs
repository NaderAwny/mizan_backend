using System.Text.Json;
using Microsoft.Extensions.Logging;
using Mizan.Application.Helpers;
using Mizan.Application.Interfaces;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Interfaces;

namespace Mizan.Application.Services;

/// <summary>
/// معالجة Webhook WhatsApp Cloud API: حالات تسليم وردود عملاء.
/// قواعد صارمة: رد "دفعت" لا يسجّل دفعاً تلقائياً أبداً (تنبيه داخلي للمالك فقط)،
/// ورد "إيقاف/STOP" يلغي الموافقة ويوقف أي تذكير منتظر للعميل.
/// </summary>
public class WhatsAppWebhookService : IWhatsAppWebhookService
{
    private static readonly string[] StopKeywords =
    {
        "ايقاف", "وقف الرسايل", "الغاء الاشتراك", "stop", "unsubscribe"
    };

    private static readonly string[] PaidKeywords =
    {
        "دفعت", "تم الدفع", "سددت", "حولت الفلوس", "paid"
    };

    // نفي الدفع يسبق كلمات الدفع حتى لا يُفهم "ما دفعتش" كتأكيد دفع.
    private static readonly string[] NotPaidKeywords =
    {
        "ما دفعتش", "مدفعتش", "لسه ما دفعت", "مش قادر ادفع"
    };

    private readonly IUnitOfWork _unitOfWork;
    private readonly IPushNotificationService _pushService;
    private readonly ILogger<WhatsAppWebhookService> _logger;

    public WhatsAppWebhookService(
        IUnitOfWork unitOfWork,
        IPushNotificationService pushService,
        ILogger<WhatsAppWebhookService> logger)
    {
        _unitOfWork = unitOfWork;
        _pushService = pushService;
        _logger = logger;
    }

    public async Task<WhatsAppWebhookResult> HandleAsync(
        string payloadJson,
        CancellationToken cancellationToken = default)
    {
        int statuses = 0;
        int replies = 0;
        int optOuts = 0;
        var ownerNotifications = new List<Notification>();

        if (string.IsNullOrWhiteSpace(payloadJson))
            return new WhatsAppWebhookResult(0, 0, 0);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(payloadJson);
        }
        catch (JsonException)
        {
            _logger.LogWarning("WhatsApp webhook payload is not valid JSON; ignored.");
            return new WhatsAppWebhookResult(0, 0, 0);
        }

        using (document)
        {
            if (!document.RootElement.TryGetProperty("entry", out var entries)
                || entries.ValueKind != JsonValueKind.Array)
            {
                return new WhatsAppWebhookResult(0, 0, 0);
            }

            foreach (var entry in entries.EnumerateArray())
            {
                if (!entry.TryGetProperty("changes", out var changes)
                    || changes.ValueKind != JsonValueKind.Array)
                    continue;

                foreach (var change in changes.EnumerateArray())
                {
                    if (!change.TryGetProperty("value", out var value))
                        continue;

                    if (value.TryGetProperty("statuses", out var statusArray)
                        && statusArray.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var status in statusArray.EnumerateArray())
                        {
                            if (await HandleStatusAsync(status, cancellationToken))
                                statuses++;
                        }
                    }

                    if (value.TryGetProperty("messages", out var messageArray)
                        && messageArray.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var message in messageArray.EnumerateArray())
                        {
                            var (handled, isOptOut) = await HandleMessageAsync(
                                message, ownerNotifications, cancellationToken);
                            if (handled)
                                replies++;
                            if (isOptOut)
                                optOuts++;
                        }
                    }
                }
            }
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        foreach (var notification in ownerNotifications)
        {
            var pushData = new Dictionary<string, string>
            {
                ["screen"] = "reminders",
                ["type"] = "whatsapp_reply"
            };
            await _pushService.SendToUserAsync(
                notification.OwnerUserId,
                new PushMessage(notification.Title, notification.Message, pushData, "whatsapp_reply"),
                cancellationToken);
        }

        return new WhatsAppWebhookResult(statuses, replies, optOuts);
    }

    private async Task<bool> HandleStatusAsync(JsonElement status, CancellationToken cancellationToken)
    {
        var providerMessageId = GetString(status, "id");
        var statusValue = GetString(status, "status")?.ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(providerMessageId) || string.IsNullOrWhiteSpace(statusValue))
            return false;

        var reminder = await _unitOfWork.OutboundReminders.GetByProviderMessageIdAsync(
            providerMessageId, cancellationToken);
        if (reminder == null)
            return false;

        var at = ParseTimestamp(GetString(status, "timestamp"));

        switch (statusValue)
        {
            case "delivered":
            case "read":
                if (reminder.Status == OutboundReminderStatus.Sent)
                    reminder.MarkDelivered(at);
                return true;
            case "failed":
                if (reminder.Status == OutboundReminderStatus.Sent
                    || reminder.Status == OutboundReminderStatus.Queued)
                {
                    reminder.MarkFailed("provider_delivery_failed");
                }
                return true;
            default:
                // sent وغيرها: لا انتقال مطلوب.
                return false;
        }
    }

    private async Task<(bool Handled, bool IsOptOut)> HandleMessageAsync(
        JsonElement message,
        List<Notification> ownerNotifications,
        CancellationToken cancellationToken)
    {
        var from = GetString(message, "from");
        var text = ExtractMessageText(message);
        if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(text))
            return (false, false);

        var fromDigits = ReminderQueueService.NormalizePhoneForWhatsApp(from);

        // أحدث تذكير مرسل لهذا الرقم خلال 30 يوماً هو سياق الرد.
        var recent = await _unitOfWork.OutboundReminders.GetRecentSentByChannelAsync(
            ReminderChannel.WhatsAppApi, DateTime.UtcNow.AddDays(-30), cancellationToken);

        var reminder = recent.FirstOrDefault(r =>
            r.Contact?.PhoneNumber != null
            && ReminderQueueService.NormalizePhoneForWhatsApp(r.Contact.PhoneNumber) == fromDigits);

        if (reminder?.Contact == null)
            return (false, false);

        var normalized = ArabicTextNormalizer.Normalize(text);
        bool isStop = StopKeywords.Any(k => normalized.Contains(k));
        bool isNotPaid = NotPaidKeywords.Any(k => normalized.Contains(k));
        bool isPaid = !isNotPaid && PaidKeywords.Any(k => normalized.Contains(k));

        var at = ParseTimestamp(GetString(message, "timestamp"));
        bool alreadyReplied = reminder.Status == OutboundReminderStatus.Replied;

        if (reminder.Status == OutboundReminderStatus.Sent
            || reminder.Status == OutboundReminderStatus.Delivered)
        {
            reminder.MarkReplied(at);
        }

        if (isStop)
        {
            reminder.Contact.SetWhatsAppOptIn(false);

            // إيقاف كل التذكيرات المنتظرة لهذا العميل عند هذا المالك.
            var queued = await _unitOfWork.OutboundReminders.GetQueuedByOwnerAsync(
                reminder.OwnerUserId, cancellationToken);
            foreach (var pending in queued.Where(r => r.ContactId == reminder.ContactId))
                pending.Cancel();

            if (!alreadyReplied)
            {
                ownerNotifications.Add(await CreateOwnerNotificationAsync(reminder, text, cancellationToken, isOptOut: true));
            }
            return (true, true);
        }

        // أي رد (دفعت أو غيره) يوقف تذكيرات هذا القسط المنتظرة،
        // لكن تسجيل الدفع نفسه قرار صاحب المحل وحده.
        var installmentReminders = await _unitOfWork.OutboundReminders.GetByInstallmentIdAsync(
            reminder.InstallmentId, reminder.OwnerUserId, cancellationToken);
        foreach (var pending in installmentReminders.Where(
                     r => r.Status == OutboundReminderStatus.Queued))
        {
            pending.Cancel();
        }

        if (!alreadyReplied)
        {
            ownerNotifications.Add(await CreateOwnerNotificationAsync(reminder, text, cancellationToken));
        }

        _logger.LogInformation(
            "WhatsApp reply for reminder {ReminderId}: paidKeyword={IsPaid}",
            reminder.Id, isPaid);

        return (true, false);
    }

    private async Task<Notification> CreateOwnerNotificationAsync(
        OutboundReminder reminder,
        string replyText,
        CancellationToken cancellationToken,
        bool isOptOut = false)
    {
        var notification = Notification.CreateWhatsAppReply(
            ownerUserId: reminder.OwnerUserId,
            transactionId: reminder.Installment?.TransactionId,
            installmentId: reminder.InstallmentId,
            contactName: reminder.Contact?.Name ?? "عميل",
            replyText: replyText,
            amount: reminder.Installment?.Amount,
            isOptOut: isOptOut);

        await _unitOfWork.Notifications.AddAsync(notification, cancellationToken);
        return notification;
    }

    private static string? ExtractMessageText(JsonElement message)
    {
        if (message.TryGetProperty("text", out var textElement)
            && textElement.TryGetProperty("body", out var body)
            && body.ValueKind == JsonValueKind.String)
        {
            return body.GetString();
        }

        if (message.TryGetProperty("button", out var buttonElement)
            && buttonElement.TryGetProperty("text", out var buttonText)
            && buttonText.ValueKind == JsonValueKind.String)
        {
            return buttonText.GetString();
        }

        if (message.TryGetProperty("interactive", out var interactive)
            && interactive.TryGetProperty("button_reply", out var buttonReply)
            && buttonReply.TryGetProperty("title", out var title)
            && title.ValueKind == JsonValueKind.String)
        {
            return title.GetString();
        }

        return null;
    }

    private static string? GetString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var value)
            && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static DateTime ParseTimestamp(string? unixSeconds)
    {
        if (long.TryParse(unixSeconds, out var seconds) && seconds > 0)
            return DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;

        return DateTime.UtcNow;
    }
}
