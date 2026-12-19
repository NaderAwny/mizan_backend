using Mizan.Application.DTOs.Telegram;

namespace Mizan.Application.Interfaces;

/// <summary>
/// أساس تيليجرام: ربط بكود مؤقت، أوامر /today و/report، وموافقة/رفض inline.
/// مقفل افتراضياً — من غير تفعيل وتوكن حقيقي مفيش أي إرسال خارجي.
/// </summary>
public interface ITelegramService
{
    bool IsEnabled { get; }

    Task<TelegramLinkCodeResponse> CreateLinkCodeAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>معالجة update جاي من webhook. بيرجع Handled=false لو تيليجرام مقفل.</summary>
    Task<TelegramWebhookResult> HandleWebhookAsync(string updateJson, CancellationToken cancellationToken = default);

    Task<AgentApprovalResponse> CreateApprovalAsync(Guid userId, CreateAgentApprovalRequest request, CancellationToken cancellationToken = default);
}

/// <summary>إرسال فعلي لتيليجرام — التنفيذ في Infrastructure، وبيبقى no-op من غير توكن.</summary>
public interface ITelegramSender
{
    Task<bool> SendMessageAsync(long chatId, string text, CancellationToken cancellationToken = default);
    Task<bool> SendApprovalAsync(long chatId, Guid approvalId, string summary, CancellationToken cancellationToken = default);
    Task<bool> AnswerCallbackAsync(string callbackQueryId, string text, CancellationToken cancellationToken = default);
}
