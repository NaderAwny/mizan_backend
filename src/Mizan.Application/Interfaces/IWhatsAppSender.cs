namespace Mizan.Application.Interfaces;

/// <summary>رسالة قالب Utility لتذكير قسط عبر WhatsApp Cloud API.</summary>
public record WhatsAppTemplateMessage(
    string ToPhoneDigits,
    string ContactName,
    decimal Amount,
    DateTime DueDateLocal,
    string Stage);

/// <summary>نتيجة إرسال. ErrorCode مختصر وآمن للعرض/التخزين (من غير توكن أو تفاصيل حساسة).</summary>
public record WhatsAppSendResult(bool Success, string? ProviderMessageId, string? ErrorCode);

public interface IWhatsAppSender
{
    /// <summary>هل الإرسال التلقائي مفعّل ومُعدّ بالكامل؟ لو لا، أي محاولة إرسال تُرفض من غير شبكة.</summary>
    bool IsConfigured { get; }

    Task<WhatsAppSendResult> SendTemplateAsync(
        WhatsAppTemplateMessage message,
        CancellationToken cancellationToken = default);
}
