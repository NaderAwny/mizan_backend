using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Telegram;
using Mizan.Application.Interfaces;
using Mizan.Core.Entities;
using Mizan.Core.Exceptions;
using Mizan.Core.Interfaces;

namespace Mizan.Application.Services;

/// <summary>
/// أساس تيليجرام: ربط حساب صاحب المحل بكود مؤقت، أوامر /today و/report،
/// وموافقة/رفض inline بتتسجل في AgentApproval.
/// وربط العملاء منفصل تماماً: /start بتوكن بادئته c_ بيروح لخدمة تذكير
/// العملاء (ربط chat_id + موافقة صريحة)، وSTOP بيلغي موافقة العميل.
/// مقفل افتراضياً: من غير Telegram:Enabled وتوكن من البيئة مفيش أي إرسال،
/// والـ webhook بيرد Handled=false من غير ما يلمس البيانات.
/// </summary>
public class TelegramService : ITelegramService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITeamService _teamService;
    private readonly ICustomerReminderService _customerReminders;
    private readonly ITelegramSender _sender;
    private readonly TelegramOptions _options;
    private readonly ILogger<TelegramService> _logger;

    public TelegramService(
        IUnitOfWork unitOfWork,
        ITeamService teamService,
        ICustomerReminderService customerReminders,
        ITelegramSender sender,
        IOptions<TelegramOptions> options,
        ILogger<TelegramService> logger)
    {
        _unitOfWork = unitOfWork;
        _teamService = teamService;
        _customerReminders = customerReminders;
        _sender = sender;
        _options = options.Value;
        _logger = logger;
    }

    public bool IsEnabled => _options.Enabled && !string.IsNullOrWhiteSpace(_options.BotToken);

    public async Task<TelegramLinkCodeResponse> CreateLinkCodeAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        if (!IsEnabled)
            throw new BadRequestException("تيليجرام لسه مش مفعّل على السيرفر. فعّله الأول من إعدادات السيرفر.");

        var minutes = _options.LinkCodeMinutes > 0 ? _options.LinkCodeMinutes : 10;
        var code = GenerateCode();
        var entity = TelegramLinkCode.Create(userId, HashCode(code), minutes);
        await _unitOfWork.Telegram.AddLinkCodeAsync(entity, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return new TelegramLinkCodeResponse
        {
            Code = code,
            ExpiresAt = entity.ExpiresAt,
            Instructions = $"افتح بوت ميزان في تيليجرام وابعت: /start {code} — الكود صالح {minutes} دقايق وبيُستخدم مرة واحدة."
        };
    }

    public async Task<AgentApprovalResponse> CreateApprovalAsync(
        Guid userId,
        CreateAgentApprovalRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Summary))
            throw new BadRequestException("ملخص طلب الموافقة مطلوب.");

        var approval = AgentApproval.Create(userId, "telegram", request.Summary, request.PayloadJson);
        await _unitOfWork.Telegram.AddApprovalAsync(approval, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var sent = false;
        if (IsEnabled)
        {
            var link = await _unitOfWork.Telegram.GetLinkByOwnerAsync(userId, cancellationToken);
            if (link != null)
                sent = await _sender.SendApprovalAsync(link.ChatId, approval.Id, approval.Summary, cancellationToken);
        }

        return new AgentApprovalResponse
        {
            Id = approval.Id,
            Summary = approval.Summary,
            Status = approval.Status.ToString().ToLowerInvariant(),
            SentToTelegram = sent,
            CreatedAt = approval.CreatedAt
        };
    }

    public async Task<TelegramWebhookResult> HandleWebhookAsync(
        string updateJson,
        CancellationToken cancellationToken = default)
    {
        if (!IsEnabled)
        {
            // مقفل: لا قراءة بيانات ولا إرسال — رد صريح إن الميزة مش مفعّلة
            return new TelegramWebhookResult { Handled = false, Action = "disabled" };
        }

        if (string.IsNullOrWhiteSpace(updateJson))
            return new TelegramWebhookResult { Handled = false, Action = "empty" };

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(updateJson);
        }
        catch (JsonException)
        {
            return new TelegramWebhookResult { Handled = false, Action = "invalid_json" };
        }

        using (document)
        {
            var root = document.RootElement;

            if (root.TryGetProperty("callback_query", out var callback))
                return await HandleCallbackAsync(callback, cancellationToken);

            if (root.TryGetProperty("message", out var message))
                return await HandleMessageAsync(message, cancellationToken);

            return new TelegramWebhookResult { Handled = false, Action = "ignored" };
        }
    }

    private async Task<TelegramWebhookResult> HandleMessageAsync(
        JsonElement message,
        CancellationToken cancellationToken)
    {
        if (!message.TryGetProperty("chat", out var chat) ||
            !chat.TryGetProperty("id", out var chatIdElement) ||
            !chatIdElement.TryGetInt64(out var chatId))
        {
            return new TelegramWebhookResult { Handled = false, Action = "no_chat" };
        }

        var text = message.TryGetProperty("text", out var textElement)
            ? textElement.GetString()?.Trim() ?? string.Empty
            : string.Empty;
        var username = message.TryGetProperty("from", out var from) &&
                       from.TryGetProperty("username", out var usernameElement)
            ? usernameElement.GetString()
            : null;

        if (text.StartsWith("/start", StringComparison.OrdinalIgnoreCase))
        {
            var code = text.Length > "/start".Length
                ? text["/start".Length..].Trim()
                : string.Empty;

            // توكن عميل (بادئة c_) = ربط عميل بموافقته، غير كود صاحب المحل تماماً
            if (code.StartsWith(
                    ICustomerReminderService.CustomerTokenPrefix, StringComparison.Ordinal))
            {
                var action = await _customerReminders.HandleCustomerStartAsync(
                    chatId, username, code, cancellationToken);
                return new TelegramWebhookResult { Handled = true, Action = action };
            }

            if (string.IsNullOrWhiteSpace(code)
                && await _customerReminders.HasActiveCustomerLinkAsync(chatId, cancellationToken))
            {
                await _sender.SendMessageAsync(
                    chatId,
                    "أهلاً بيك في ميزان 🤖 انت مربوط لاستقبال تذكيرات أقساطك هنا. لإيقافها ابعت STOP.",
                    cancellationToken);
                return new TelegramWebhookResult { Handled = true, Action = "customer_start" };
            }

            return await HandleStartAsync(chatId, username, code, cancellationToken);
        }

        // STOP بيلغي موافقة العميل فوراً (حتى لو نفس المحادثة مربوطة كصاحب محل كمان)
        if (IsStopCommand(text)
            && await _customerReminders.HandleStopAsync(chatId, cancellationToken))
        {
            return new TelegramWebhookResult { Handled = true, Action = "customer_consent_revoked" };
        }

        var command = text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?.ToLowerInvariant();
        // أوامر البوت ممكن تيجي بصيغة /today@BotName
        if (command != null && command.Contains('@'))
            command = command[..command.IndexOf('@')];

        if (command is "/today" or "/report")
        {
            var link = await _unitOfWork.Telegram.GetLinkByChatIdAsync(chatId, cancellationToken);
            if (link == null)
            {
                // عميل مربوط للتذكيرات بس: ما نعرضش عليه أوامر صاحب المحل
                if (await _customerReminders.HasActiveCustomerLinkAsync(chatId, cancellationToken))
                {
                    await _sender.SendMessageAsync(
                        chatId,
                        "المحادثة دي مربوطة لاستقبال تذكيرات أقساطك بس. لإيقافها ابعت STOP، ولأي استفسار كلّم المحل.",
                        cancellationToken);
                    return new TelegramWebhookResult { Handled = true, Action = "customer_only" };
                }

                await _sender.SendMessageAsync(
                    chatId,
                    "المحادثة دي لسه مش مربوطة بحساب ميزان. افتح التطبيق واطلب كود ربط، وبعدين ابعت /start والكود.",
                    cancellationToken);
                return new TelegramWebhookResult { Handled = true, Action = "not_linked" };
            }

            var report = await _teamService.GetMorningReportTextAsync(link.OwnerUserId, cancellationToken);
            await _sender.SendMessageAsync(chatId, report, cancellationToken);
            return new TelegramWebhookResult { Handled = true, Action = command.TrimStart('/') };
        }

        if (await _customerReminders.HasActiveCustomerLinkAsync(chatId, cancellationToken)
            && await _unitOfWork.Telegram.GetLinkByChatIdAsync(chatId, cancellationToken) == null)
        {
            await _sender.SendMessageAsync(
                chatId,
                "أنا بوت ميزان 🤖 المحادثة دي لاستقبال تذكيرات أقساطك. لإيقافها ابعت STOP.",
                cancellationToken);
            return new TelegramWebhookResult { Handled = true, Action = "customer_help" };
        }

        await _sender.SendMessageAsync(
            chatId,
            "أنا بوت ميزان 🤖 الأوامر المتاحة: /today لتقرير النهارده، /report للتقرير الكامل.",
            cancellationToken);
        return new TelegramWebhookResult { Handled = true, Action = "help" };
    }

    private async Task<TelegramWebhookResult> HandleStartAsync(
        long chatId,
        string? username,
        string code,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            await _sender.SendMessageAsync(
                chatId,
                "أهلاً بيك في ميزان 🤖 عشان أربط حسابك، اطلب كود ربط من التطبيق وابعت: /start والكود.",
                cancellationToken);
            return new TelegramWebhookResult { Handled = true, Action = "start_no_code" };
        }

        var linkCode = await _unitOfWork.Telegram.GetLinkCodeByHashAsync(HashCode(code), cancellationToken);
        if (linkCode == null || !linkCode.IsUsable(DateTime.UtcNow))
        {
            await _sender.SendMessageAsync(
                chatId,
                "الكود ده غلط أو انتهت صلاحيته. اطلب كود جديد من التطبيق وحاول تاني.",
                cancellationToken);
            return new TelegramWebhookResult { Handled = true, Action = "link_code_invalid" };
        }

        linkCode.MarkUsed();
        _unitOfWork.Telegram.UpdateLinkCode(linkCode);

        var existing = await _unitOfWork.Telegram.GetLinkByOwnerAsync(linkCode.OwnerUserId, cancellationToken);
        if (existing == null)
        {
            await _unitOfWork.Telegram.AddLinkAsync(
                TelegramLink.Create(linkCode.OwnerUserId, chatId, username), cancellationToken);
        }
        else
        {
            existing.Relink(chatId, username);
            _unitOfWork.Telegram.UpdateLink(existing);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        await _sender.SendMessageAsync(
            chatId,
            "تم ربط حسابك بميزان بنجاح ✅ ابعت /today عشان تشوف تقرير النهارده.",
            cancellationToken);
        return new TelegramWebhookResult { Handled = true, Action = "linked" };
    }

    private async Task<TelegramWebhookResult> HandleCallbackAsync(
        JsonElement callback,
        CancellationToken cancellationToken)
    {
        var callbackId = callback.TryGetProperty("id", out var idElement)
            ? idElement.GetString() ?? string.Empty
            : string.Empty;
        var data = callback.TryGetProperty("data", out var dataElement)
            ? dataElement.GetString() ?? string.Empty
            : string.Empty;

        long? chatId = null;
        if (callback.TryGetProperty("message", out var message) &&
            message.TryGetProperty("chat", out var chat) &&
            chat.TryGetProperty("id", out var chatIdElement) &&
            chatIdElement.TryGetInt64(out var parsedChatId))
        {
            chatId = parsedChatId;
        }

        var parts = data.Split(':', 2);
        if (parts.Length != 2 ||
            (parts[0] != "approve" && parts[0] != "reject") ||
            !Guid.TryParse(parts[1], out var approvalId) ||
            chatId == null)
        {
            await _sender.AnswerCallbackAsync(callbackId, "طلب غير مفهوم.", cancellationToken);
            return new TelegramWebhookResult { Handled = true, Action = "callback_invalid" };
        }

        var link = await _unitOfWork.Telegram.GetLinkByChatIdAsync(chatId.Value, cancellationToken);
        if (link == null)
        {
            await _sender.AnswerCallbackAsync(callbackId, "المحادثة دي مش مربوطة بحساب ميزان.", cancellationToken);
            return new TelegramWebhookResult { Handled = true, Action = "callback_not_linked" };
        }

        var approval = await _unitOfWork.Telegram.GetApprovalByIdAsync(
            approvalId, link.OwnerUserId, cancellationToken);
        if (approval == null)
        {
            await _sender.AnswerCallbackAsync(callbackId, "طلب الموافقة ده مش موجود.", cancellationToken);
            return new TelegramWebhookResult { Handled = true, Action = "approval_not_found" };
        }

        var approved = parts[0] == "approve";
        var decided = approval.Decide(approved, chatId.Value);
        if (decided)
        {
            _unitOfWork.Telegram.UpdateApproval(approval);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        var answer = decided
            ? approved ? "تمت الموافقة ✅" : "تم الرفض ❌"
            : "الطلب ده اتقرر قبل كده.";
        await _sender.AnswerCallbackAsync(callbackId, answer, cancellationToken);
        await _sender.SendMessageAsync(
            chatId.Value,
            $"{answer}\n{approval.Summary}",
            cancellationToken);

        _logger.LogInformation(
            "Telegram approval {ApprovalId} decided: {Status} (new={Decided})",
            approval.Id, approval.Status, decided);

        return new TelegramWebhookResult
        {
            Handled = true,
            Action = approved ? "approved" : "rejected"
        };
    }

    private static bool IsStopCommand(string text)
    {
        var normalized = text.Trim().ToLowerInvariant();
        if (normalized.Contains('@'))
            normalized = normalized[..normalized.IndexOf('@')];
        return normalized is "stop" or "/stop" or "إيقاف" or "ايقاف" or "وقف";
    }

    private static string GenerateCode()
    {
        // 8 رموز من أبجدية واضحة (من غير 0/O و1/I) عشان تتكتب بسهولة
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var bytes = RandomNumberGenerator.GetBytes(8);
        var chars = bytes.Select(b => alphabet[b % alphabet.Length]).ToArray();
        return new string(chars);
    }

    private static string HashCode(string code)
    {
        var normalized = code.Trim().ToUpperInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash);
    }
}
