using System.Text.Json;
using Mizan.Application.DTOs.CompanyFlow;

namespace Mizan.Application.DTOs.Company;

// ── إعدادات (أسماء فقط في التقرير؛ القيم من البيئة/الإعدادات، لا أسرار في الكود) ──
public class CompanyOptions
{
    public const string SectionName = "Company";
    public string PublicBaseUrl { get; set; } = string.Empty;
    public int CustomerCardLinkDays { get; set; } = 90;
    public bool EngineEnabled { get; set; } = true;
    public int EngineIntervalMinutes { get; set; } = 30;
    public int WorkStartHour { get; set; } = 9;
    public int WorkEndHour { get; set; } = 21;
    public int MaxMessagesPerCustomerPerDay { get; set; } = 1;
}

public class TelegramOptions
{
    public const string SectionName = "Telegram";
    public string BotToken { get; set; } = string.Empty;
    public string BotUsername { get; set; } = string.Empty;
    public string WebhookSecret { get; set; } = string.Empty;
}

public class WebPushOptions
{
    public const string SectionName = "WebPush";
    public string PublicKey { get; set; } = string.Empty;
    public string PrivateKey { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public bool Configured => !string.IsNullOrWhiteSpace(PublicKey) && !string.IsNullOrWhiteSpace(PrivateKey);
}

// ── فلو شات ──
public class CompanyFlowChatRequest
{
    public string Message { get; set; } = string.Empty;
    public JsonElement? Flow { get; set; }
    public string? FlowJson { get; set; }
}

public class CompanyFlowChatResponse
{
    public string Reply { get; set; } = string.Empty;
    public JsonElement Flow { get; set; }
    public string Explanation { get; set; } = string.Empty;
    public bool UsedGemini { get; set; }
}

// ── لوحة الشركة ──
public class CompanyChannelDto
{
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool Configured { get; set; }
    public bool Active { get; set; }
    public string Note { get; set; } = string.Empty;
}

public class CompanyActivityDto
{
    public Guid Id { get; set; }
    public string Type { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public Guid? ContactId { get; set; }
    public decimal? Amount { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class CompanyDashboardDto
{
    public bool IsActive { get; set; }
    public decimal CollectedThisMonth { get; set; }
    public int CollectedInstallmentsCount { get; set; }
    public int PendingApprovalsCount { get; set; }
    public int PromisesTomorrowCount { get; set; }
    public CompanyActivityDto? LastActivity { get; set; }
    public List<CompanyChannelDto> Channels { get; set; } = new();
}

public class CompanyApprovalDto
{
    public Guid Id { get; set; }
    public string Type { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public Guid? ContactId { get; set; }
    public string ContactName { get; set; } = string.Empty;
    public Guid? InstallmentId { get; set; }
    public decimal Amount { get; set; }
    public string? Channel { get; set; }
    public string? SenderName { get; set; }
    public string? Reference { get; set; }
    public string? Note { get; set; }
    public string? SuggestedMatch { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? DecidedAt { get; set; }
}

public class CompanySuggestionDto
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string NodeType { get; set; } = string.Empty;
}

public class AcceptSuggestionResponse
{
    public CompanySuggestionDto Suggestion { get; set; } = new();
    public CompanyFlowDto Flow { get; set; } = new();
}

public class CompanyTemplateDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public JsonElement Flow { get; set; }
    public string FlowJson { get; set; } = "{}";
}

public class CreateTransferRequest
{
    public decimal Amount { get; set; }
    public string SenderName { get; set; } = string.Empty;
    public string Channel { get; set; } = string.Empty; // instapay | vodafone_cash
    public string? Reference { get; set; }
}

public class CompanyRunResultDto
{
    public int OwnersProcessed { get; set; }
    public int MessagesSent { get; set; }
    public int MessagesSkipped { get; set; }
    public int AlertsCreated { get; set; }
    public string Note { get; set; } = string.Empty;
}

// ── كارت العميل ──
public class CreateCustomerCardLinkRequest
{
    public Guid ContactId { get; set; }
}

public class CustomerCardLinkDto
{
    public string Token { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string QrPayload { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }
}

public class CustomerCardDto
{
    public string ShopName { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string? DueDate { get; set; }
    public decimal Remaining { get; set; }
    public int PaidCount { get; set; }
    public int TotalCount { get; set; }
    public string Status { get; set; } = string.Empty;
    public bool CanReply { get; set; }
}

public class CustomerCardReplyRequest
{
    public string Reply { get; set; } = string.Empty; // pay_tomorrow | paid | circumstance
    public string? Type { get; set; } // بديل مقبول لنفس القيمة
    public string? Note { get; set; }
}

public class PushSubscriptionRequest
{
    public string Endpoint { get; set; } = string.Empty;
    public string P256dh { get; set; } = string.Empty;
    public string Auth { get; set; } = string.Empty;
}

public class VapidPublicKeyDto
{
    public string? PublicKey { get; set; }
    public bool Configured { get; set; }
}

// ── Telegram ──
public class TelegramStatusDto
{
    public bool Configured { get; set; }
    public bool OwnerLinked { get; set; }
    public string? BotUsername { get; set; }
}

public class CreateTelegramLinkCodeRequest
{
    public Guid? ContactId { get; set; }
}

public class TelegramLinkCodeDto
{
    public string Code { get; set; } = string.Empty;
    public string? DeepLink { get; set; }
    public string QrPayload { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }
    public bool Configured { get; set; }
}
