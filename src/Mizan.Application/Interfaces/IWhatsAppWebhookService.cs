namespace Mizan.Application.Interfaces;

/// <summary>حصيلة معالجة Webhook واتساب واحدة (للسجلات والاختبارات).</summary>
public record WhatsAppWebhookResult(
    int StatusesProcessed,
    int RepliesProcessed,
    int OptOutsProcessed);

public interface IWhatsAppWebhookService
{
    /// <summary>
    /// يعالج حمولة Webhook من Meta: حالات تسليم/فشل وردود عملاء.
    /// رد "دفعت" ينبّه المالك داخلياً فقط ولا يسجّل دفعاً تلقائياً أبداً.
    /// رد "إيقاف/STOP" يلغي WhatsAppOptIn ويوقف التذكيرات المنتظرة.
    /// </summary>
    Task<WhatsAppWebhookResult> HandleAsync(
        string payloadJson,
        CancellationToken cancellationToken = default);
}
