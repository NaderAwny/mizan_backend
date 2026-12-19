using System.Text.Json;
using Mizan.Application.DTOs.Company;
using Mizan.Application.DTOs.CompanyFlow;

namespace Mizan.Application.Interfaces;

public interface ICompanyService
{
    Task<CompanyDashboardDto> GetDashboardAsync(Guid ownerUserId, CancellationToken ct = default);
    Task<IReadOnlyList<CompanyActivityDto>> GetActivityAsync(Guid ownerUserId, int take = 50, CancellationToken ct = default);
    Task<IReadOnlyList<CompanyApprovalDto>> GetApprovalsAsync(Guid ownerUserId, string? status = null, CancellationToken ct = default);
    Task<CompanyApprovalDto> ApproveAsync(Guid ownerUserId, Guid approvalId, CancellationToken ct = default);
    Task<CompanyApprovalDto> RejectAsync(Guid ownerUserId, Guid approvalId, CancellationToken ct = default);
    Task<CompanyDashboardDto> StopAllAsync(Guid ownerUserId, CancellationToken ct = default);
    Task<CompanyDashboardDto> StartAsync(Guid ownerUserId, CancellationToken ct = default);
    Task<IReadOnlyList<CompanySuggestionDto>> GetSuggestionsAsync(Guid ownerUserId, CancellationToken ct = default);
    Task<AcceptSuggestionResponse> AcceptSuggestionAsync(Guid ownerUserId, string suggestionId, CancellationToken ct = default);
    Task DismissSuggestionAsync(Guid ownerUserId, string suggestionId, CancellationToken ct = default);
    IReadOnlyList<CompanyTemplateDto> GetTemplates();
    Task<CompanyApprovalDto> CreateTransferAsync(Guid ownerUserId, CreateTransferRequest request, CancellationToken ct = default);
}

public interface ICustomerCardService
{
    Task<CustomerCardLinkDto> CreateLinkAsync(Guid ownerUserId, Guid contactId, CancellationToken ct = default);
    Task<CustomerCardDto> GetCardAsync(string token, CancellationToken ct = default);
    Task<string> ReplyAsync(string token, CustomerCardReplyRequest request, CancellationToken ct = default);
    Task SubscribePushAsync(string token, PushSubscriptionRequest request, CancellationToken ct = default);
    VapidPublicKeyDto GetVapidPublicKey();
}

public interface ITelegramService
{
    Task<TelegramStatusDto> GetStatusAsync(Guid ownerUserId, CancellationToken ct = default);
    Task<TelegramLinkCodeDto> CreateLinkCodeAsync(Guid ownerUserId, Guid? contactId, CancellationToken ct = default);
    /// <summary>يعالج تحديث webhook. يرجع نص رد اختياري يُرسل للشات.</summary>
    Task<string?> HandleWebhookAsync(JsonElement update, CancellationToken ct = default);
}

public interface ICompanyEngine
{
    Task<CompanyRunResultDto> RunAsync(CancellationToken ct = default);
}

/// <summary>إرسال Telegram Bot API — يعمل فقط لو التوكن مهيأ، وإلا false بصدق.</summary>
public interface ITelegramSender
{
    bool Configured { get; }
    Task<bool> SendAsync(long chatId, string text, CancellationToken ct = default);
}

/// <summary>Web Push قياسي (VAPID + RFC 8291) — يعمل فقط لو المفاتيح مهيأة.</summary>
public interface IWebPushSender
{
    bool Configured { get; }
    Task<bool> SendAsync(string endpoint, string p256dh, string auth, string title, string body, string? url = null, CancellationToken ct = default);
}
