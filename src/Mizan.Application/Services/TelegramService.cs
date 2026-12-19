using System.Text.Json;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Company;
using Mizan.Application.Interfaces;
using Mizan.Core.Entities;
using Mizan.Core.Exceptions;
using Mizan.Core.Interfaces;

namespace Mizan.Application.Services;

/// <summary>
/// Telegram مساعد: ربط مرة واحدة بكود + Start، إيقاف بـ /stop،
/// ولا إرسال دون ربط وموافقة. بلا توكن بوت: غير مفعل بصدق.
/// </summary>
public class TelegramService : ITelegramService
{
    private readonly ICompanyRepository _repo;
    private readonly CompanyReplyHandler _replyHandler;
    private readonly ITelegramSender _sender;
    private readonly TelegramOptions _options;

    public TelegramService(
        ICompanyRepository repo,
        CompanyReplyHandler replyHandler,
        ITelegramSender sender,
        IOptions<TelegramOptions> options)
    {
        _repo = repo;
        _replyHandler = replyHandler;
        _sender = sender;
        _options = options.Value;
    }

    public async Task<TelegramStatusDto> GetStatusAsync(Guid ownerUserId, CancellationToken ct = default)
    {
        var ownerLink = await _repo.GetTelegramLinkAsync(ownerUserId, null, ct);
        return new TelegramStatusDto
        {
            Configured = _sender.Configured,
            OwnerLinked = ownerLink?.IsLinked ?? false,
            BotUsername = string.IsNullOrWhiteSpace(_options.BotUsername) ? null : _options.BotUsername
        };
    }

    public async Task<TelegramLinkCodeDto> CreateLinkCodeAsync(Guid ownerUserId, Guid? contactId, CancellationToken ct = default)
    {
        if (contactId.HasValue)
        {
            _ = await _repo.GetContactAsync(ownerUserId, contactId.Value, ct)
                ?? throw new NotFoundException("العميل غير موجود");
        }

        var code = CompanyTokenHelper.NewCode();
        var expires = DateTime.UtcNow.AddMinutes(30);
        var existing = await _repo.GetTelegramLinkAsync(ownerUserId, contactId, ct);
        if (existing == null)
        {
            await _repo.AddTelegramLinkAsync(TelegramLink.CreatePending(
                ownerUserId, contactId, CompanyTokenHelper.Hash(code), expires), ct);
        }
        else
        {
            existing.RefreshCode(CompanyTokenHelper.Hash(code), expires);
        }
        await _repo.SaveChangesAsync(ct);

        var deepLink = string.IsNullOrWhiteSpace(_options.BotUsername)
            ? null
            : $"https://t.me/{_options.BotUsername.TrimStart('@')}?start={code}";
        return new TelegramLinkCodeDto
        {
            Code = code,
            DeepLink = deepLink,
            QrPayload = deepLink ?? code,
            ExpiresAt = expires,
            Configured = _sender.Configured
        };
    }

    public async Task<string?> HandleWebhookAsync(JsonElement update, CancellationToken ct = default)
    {
        if (!update.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object)
            return null;
        if (!message.TryGetProperty("chat", out var chat) ||
            !chat.TryGetProperty("id", out var chatIdElement) ||
            !chatIdElement.TryGetInt64(out var chatId))
            return null;
        var text = message.TryGetProperty("text", out var textElement) &&
                   textElement.ValueKind == JsonValueKind.String
            ? (textElement.GetString() ?? string.Empty).Trim()
            : string.Empty;
        if (text.Length == 0) return null;

        // /start CODE — ربط وموافقة
        if (text.StartsWith("/start", StringComparison.OrdinalIgnoreCase))
        {
            var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
                return "أهلًا بيك في ميزان. امسح QR الربط من المحل أو ابعت كود الربط بعد /start.";
            var link = await _repo.GetTelegramByCodeHashAsync(
                CompanyTokenHelper.Hash(parts[1].Trim().ToUpperInvariant()), ct);
            if (link == null || link.CodeExpiresAt == null || link.CodeExpiresAt < DateTime.UtcNow)
                return "كود الربط غير صالح أو انتهى. اطلب كود جديد من المحل.";
            link.LinkChat(chatId);
            await _repo.AddActivityAsync(CompanyActivity.Create(link.OwnerUserId, "telegram_linked",
                "اتربط Telegram",
                link.ContactId == null ? "صاحب المحل ربط Telegram." : "عميل ربط Telegram بموافقته.",
                link.ContactId), ct);
            await _repo.SaveChangesAsync(ct);
            return "اتربطت بنجاح. هنبعت لك تذكيرات الأقساط هنا، واكتب /stop في أي وقت للإيقاف.";
        }

        var existing = await _repo.GetTelegramByChatAsync(chatId, ct);
        if (existing == null)
            return "حسابك مش مرتبط بميزان لسه. امسح QR الربط من المحل.";

        if (text.StartsWith("/stop", StringComparison.OrdinalIgnoreCase) ||
            CustomerReplyClassifier.Classify(text) == "opt_out")
        {
            existing.OptOut();
            await _repo.AddActivityAsync(CompanyActivity.Create(existing.OwnerUserId, "telegram_opt_out",
                "إيقاف Telegram", "طلب إيقاف رسائل Telegram.", existing.ContactId), ct);
            await _repo.SaveChangesAsync(ct);
            return "تمام، وقفنا رسائل Telegram.";
        }

        if (existing.ContactId == null)
            return "أهلًا بيك. الشركة شغالة في الخلفية، والموافقات توصلك في التطبيق.";

        var contact = await _repo.GetContactAsync(existing.OwnerUserId, existing.ContactId.Value, ct);
        if (contact == null) return null;
        var kind = CustomerReplyClassifier.Classify(text);
        return await _replyHandler.HandleAsync(
            existing.OwnerUserId, contact, kind, text, "Telegram", ct);
    }
}
