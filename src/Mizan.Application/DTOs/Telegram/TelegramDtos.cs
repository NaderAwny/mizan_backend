namespace Mizan.Application.DTOs.Telegram;

/// <summary>
/// إعدادات تيليجرام (قسم Telegram). مقفلة افتراضياً، والتوكن بييجي من متغير
/// البيئة Telegram__BotToken بس — مش من appsettings ولا من الموبايل.
/// </summary>
public class TelegramOptions
{
    public const string SectionName = "Telegram";

    public bool Enabled { get; set; } = false;
    public string BotToken { get; set; } = string.Empty;
    public string WebhookSecret { get; set; } = string.Empty;
    public int LinkCodeMinutes { get; set; } = 10;

    /// <summary>
    /// يوزرنيم البوت من غير @ (من BotFather) — لازم عشان لينك ربط العميل
    /// https://t.me/&lt;BotUsername&gt;?start=&lt;token&gt;. مش سر: ممكن ييجي من
    /// appsettings أو متغير البيئة Telegram__BotUsername.
    /// </summary>
    public string BotUsername { get; set; } = string.Empty;

    /// <summary>صلاحية لينك ربط العميل بالأيام (QR/لينك بيتبعت للعميل فأطول من كود صاحب المحل).</summary>
    public int CustomerLinkTokenDays { get; set; } = 7;
}

public class TelegramLinkCodeResponse
{
    public string Code { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }
    public string Instructions { get; set; } = string.Empty;
}

public class TelegramWebhookResult
{
    public bool Handled { get; set; }
    public string? Action { get; set; }
}

public class CreateAgentApprovalRequest
{
    public string Summary { get; set; } = string.Empty;
    public string? PayloadJson { get; set; }
}

public class AgentApprovalResponse
{
    public Guid Id { get; set; }
    public string Summary { get; set; } = string.Empty;

    /// <summary>pending | approved | rejected</summary>
    public string Status { get; set; } = "pending";

    /// <summary>true لو اتبعتت فعلاً لتيليجرام (مفعّل + مربوط).</summary>
    public bool SentToTelegram { get; set; }
    public DateTime CreatedAt { get; set; }
}
