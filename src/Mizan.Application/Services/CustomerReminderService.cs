using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Team;
using Mizan.Application.DTOs.Telegram;
using Mizan.Application.Helpers;
using Mizan.Application.Interfaces;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Exceptions;
using Mizan.Core.Interfaces;
using Mizan.Core.Time;

namespace Mizan.Application.Services;

/// <summary>
/// قناة تذكير عملاء وكيل التحصيل — تيليجرام + إيميل، بصدق تقني:
/// البوت ما يبعتش برقم التليفون لوحده. العميل يفتح لينك/QR البوت ويدوس
/// Start مرة واحدة بالتوكن المربوط بيه (hash، انتهاء، مرة واحدة)، فيتربط
/// chat_id وتتسجل موافقة صريحة بتاريخها. STOP يلغي الموافقة فوراً.
///
/// تحقق صارم قبل أي إرسال:
/// - رقم مصري صحيح على العميل شرط لكل القنوات — اللي مش حاطط رقم ما يتبعتلوش أبداً.
/// - تيليجرام: ربط + موافقة فعالة + تيليجرام مفعّل على السيرفر.
/// - إيميل: قناة موازية لو موجود وصحيح الشكل (fallback في وضع auto).
/// - إلغاء الموافقة (STOP/صاحب المحل) بيوقف كل القنوات لحد ربط جديد،
///   وقائمة منع التواصل بتاعة صاحب المحل فوق الكل.
/// - وضع المساعد: تأكيد صاحب المحل قبل الإرسال. الطيار الآلي ضمن حدوده:
///   ما يبعتش لوحده للمرحلة المتصعدة (تأخير &gt; 30 يوم) ولا مرتين في اليوم.
/// كل محاولة إرسال بتتسجل (قناة/حالة/سبب منع) — المعاينة بس من غير سجل.
/// واتساب الرسمي/SMS/المكالمات مش دلوقتي — بعد أول دخل.
/// </summary>
public partial class CustomerReminderService : ICustomerReminderService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITelegramSender _telegramSender;
    private readonly IEmailService _emailService;
    private readonly TelegramOptions _options;
    private readonly ILogger<CustomerReminderService> _logger;

    public CustomerReminderService(
        IUnitOfWork unitOfWork,
        ITelegramSender telegramSender,
        IEmailService emailService,
        IOptions<TelegramOptions> options,
        ILogger<CustomerReminderService> logger)
    {
        _unitOfWork = unitOfWork;
        _telegramSender = telegramSender;
        _emailService = emailService;
        _options = options.Value;
        _logger = logger;
    }

    private bool IsTelegramEnabled =>
        _options.Enabled && !string.IsNullOrWhiteSpace(_options.BotToken);

    // ───────────────────────── ربط العميل ─────────────────────────

    public async Task<CustomerTelegramLinkResponse> CreateCustomerLinkAsync(
        Guid userId, Guid contactId, CancellationToken cancellationToken = default)
    {
        if (!IsTelegramEnabled)
            throw new BadRequestException("تيليجرام لسه مش مفعّل على السيرفر. فعّله الأول من إعدادات السيرفر.");

        var botUsername = NormalizeBotUsername(_options.BotUsername)
            ?? throw new BadRequestException(
                "يوزرنيم بوت تيليجرام مش مضبوط على السيرفر (Telegram__BotUsername) — من غيره مفيش لينك ربط للعميل.");

        var contact = await LoadContactAsync(userId, contactId, cancellationToken);
        if (!contact.IsActive)
            throw new BadRequestException($"العميل {contact.Name} مش نشط — فعّله الأول قبل ربط تيليجرام.");

        // الرقم شرط قبل الربط نفسه: مفيش ربط/تذكير لعميل من غير رقم مصري صحيح
        var phone = EgyptianPhone.TryNormalize(contact.PhoneNumber)
            ?? throw new BadRequestException(string.IsNullOrWhiteSpace(contact.PhoneNumber)
                ? $"العميل {contact.Name} مش حاطط رقم موبايل — ضيف رقمه الأول، من غير رقم مفيش ربط ولا تذكير."
                : $"رقم العميل {contact.Name} مش رقم موبايل مصري صحيح (11 رقم بيبدأ بـ 010 أو 011 أو 012 أو 015) — صححه الأول.");

        // توكن جديد بيلغي أي توكن قبله لسه ما اتستخدمش (لينك قديم اتبعت/اتصور ما يشتغلش)
        var unused = await _unitOfWork.CollectionReminders
            .GetUnusedCustomerLinkTokensAsync(userId, contactId, cancellationToken);
        foreach (var old in unused)
        {
            old.Revoke();
            _unitOfWork.CollectionReminders.UpdateCustomerLinkToken(old);
        }

        var days = _options.CustomerLinkTokenDays is > 0 and <= 30
            ? _options.CustomerLinkTokenDays
            : 7;
        var token = GenerateCustomerToken();
        var entity = ContactTelegramLinkToken.Create(
            userId, contactId, HashToken(token), DateTime.UtcNow.AddDays(days));
        await _unitOfWork.CollectionReminders.AddCustomerLinkTokenAsync(entity, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var deepLink = $"https://t.me/{botUsername}?start={token}";
        return new CustomerTelegramLinkResponse
        {
            ContactId = contact.Id,
            ContactName = contact.Name,
            PhoneNumber = phone,
            DeepLink = deepLink,
            QrPayload = deepLink,
            Token = token,
            StartCommand = $"/start {token}",
            ExpiresAt = entity.ExpiresAt,
            Instructions =
                $"ابعت اللينك ده لـ {contact.Name} أو خليه يمسح الـ QR، ويدوس Start في بوت ميزان مرة واحدة. " +
                $"اللينك صالح {days} أيام وبيُستخدم مرة واحدة، وبعده بس نقدر نبعتله تذكيرات على تيليجرام."
        };
    }

    public async Task<CustomerChannelStatusResponse> GetCustomerChannelStatusAsync(
        Guid userId, Guid contactId, CancellationToken cancellationToken = default)
    {
        var contact = await LoadContactAsync(userId, contactId, cancellationToken);
        return await BuildStatusAsync(userId, contact, cancellationToken);
    }

    public async Task<CustomerChannelStatusResponse> RevokeCustomerLinkAsync(
        Guid userId, Guid contactId, CancellationToken cancellationToken = default)
    {
        var contact = await LoadContactAsync(userId, contactId, cancellationToken);
        var link = await _unitOfWork.CollectionReminders
            .GetCustomerLinkByContactAsync(userId, contactId, cancellationToken);

        if (link != null && link.RevokeConsent("owner"))
        {
            _unitOfWork.CollectionReminders.UpdateCustomerLink(link);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return await BuildStatusAsync(userId, contact, cancellationToken);
    }

    // ───────────────────────── معاينة وإرسال ─────────────────────────

    public async Task<ReminderDispatchResponse> PreviewReminderAsync(
        Guid userId, Guid contactId, ReminderDispatchRequest request,
        CancellationToken cancellationToken = default)
    {
        var evaluation = await EvaluateAsync(
            userId, contactId, request ?? new ReminderDispatchRequest(),
            confirmed: false, cancellationToken);
        return ToResponse(evaluation, isPreview: true);
    }

    public async Task<ReminderDispatchResponse> SendReminderAsync(
        Guid userId, Guid contactId, SendReminderRequest request,
        CancellationToken cancellationToken = default)
    {
        request ??= new SendReminderRequest();
        var evaluation = await EvaluateAsync(
            userId, contactId, request, request.Confirmed, cancellationToken);
        var response = ToResponse(evaluation, isPreview: false);
        var attempts = new List<ReminderAttemptDto>();

        async Task LogAttemptAsync(ReminderChannel channel, ReminderSendStatus status, string? reason)
        {
            var log = CollectionReminderLog.Create(
                userId,
                evaluation.Contact.Id,
                evaluation.Installment?.Id,
                channel,
                status,
                reason,
                evaluation.MessageText,
                evaluation.Installment?.Amount,
                evaluation.DueLocal,
                evaluation.ModeText,
                request.Confirmed);
            await _unitOfWork.CollectionReminders.AddReminderLogAsync(log, cancellationToken);
            attempts.Add(new ReminderAttemptDto
            {
                Channel = ChannelText(channel),
                Status = status.ToString().ToLowerInvariant(),
                BlockReason = reason,
                Message = status == ReminderSendStatus.Sent
                    ? "اتبعت التذكير."
                    : ReasonMessage(reason),
                LogId = log.Id
            });
        }

        if (evaluation.GlobalBlockReason != null)
        {
            // اتمنع قبل اختيار قناة أصلاً (رقم/منع تواصل/موافقة ملغية/مفيش قسط)
            await LogAttemptAsync(ReminderChannel.None, ReminderSendStatus.Blocked, evaluation.GlobalBlockReason);
            response.Status = "blocked";
            response.Channel = "none";
            response.Summary = ReasonMessage(evaluation.GlobalBlockReason);
        }
        else if (evaluation.PreferredChannel == ReminderChannel.None)
        {
            // القناة المطلوبة (أو القناتين في auto) مش جاهزة — نسجل كل محاولة بسببها
            if (evaluation.RequestedChannel is "telegram" or "auto")
                await LogAttemptAsync(ReminderChannel.Telegram, ReminderSendStatus.Blocked, evaluation.TelegramBlockReason);
            if (evaluation.RequestedChannel is "email" or "auto")
                await LogAttemptAsync(ReminderChannel.Email, ReminderSendStatus.Blocked, evaluation.EmailBlockReason);

            response.Status = "blocked";
            response.Channel = "none";
            response.Summary = ReasonMessage(
                evaluation.RequestedChannel == "email"
                    ? evaluation.EmailBlockReason
                    : evaluation.TelegramBlockReason ?? evaluation.EmailBlockReason);
        }
        else if (evaluation.RequiresConfirmation && !request.Confirmed)
        {
            await LogAttemptAsync(
                evaluation.PreferredChannel, ReminderSendStatus.Blocked, "confirmation_required");
            response.Status = "needs_confirmation";
            response.Summary = evaluation.Mode == AgentMode.Assistant
                ? "وضع المساعد: راجع الرسالة وأكّد الإرسال الأول."
                : evaluation.SentToday
                    ? "العميل اتذكّر النهارده خلاص — إرسال تاني محتاج تأكيدك."
                    : "القسط متأخر أكتر من 30 يوم (مرحلة تصعيد) — الإرسال محتاج تأكيدك حتى في الطيار الآلي.";
        }
        else
        {
            var sent = await TrySendAsync(evaluation, evaluation.PreferredChannel, cancellationToken);
            await LogAttemptAsync(
                evaluation.PreferredChannel,
                sent ? ReminderSendStatus.Sent : ReminderSendStatus.Failed,
                sent ? null : "send_failed");

            // fallback للإيميل في auto بس لو تيليجرام فشل فعلاً والإيميل جاهز
            if (!sent
                && evaluation.RequestedChannel == "auto"
                && evaluation.PreferredChannel == ReminderChannel.Telegram
                && evaluation.EmailBlockReason == null)
            {
                sent = await TrySendAsync(evaluation, ReminderChannel.Email, cancellationToken);
                await LogAttemptAsync(
                    ReminderChannel.Email,
                    sent ? ReminderSendStatus.Sent : ReminderSendStatus.Failed,
                    sent ? null : "send_failed");
                if (sent)
                    response.Channel = "email";
            }

            response.Status = sent ? "sent" : "failed";
            response.Summary = sent
                ? $"اتبعت تذكير لـ {evaluation.Contact.Name} على {(response.Channel == "email" ? "الإيميل" : "تيليجرام")}."
                : "الإرسال فشل — اتسجل في سجل الإرسال، حاول تاني أو راجع إعدادات القناة.";
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        response.Attempts = attempts;
        return response;
    }

    public async Task<IReadOnlyList<CollectionReminderLogDto>> GetReminderLogsAsync(
        Guid userId, Guid contactId, int take = 20, CancellationToken cancellationToken = default)
    {
        await LoadContactAsync(userId, contactId, cancellationToken);
        var logs = await _unitOfWork.CollectionReminders.GetReminderLogsAsync(
            userId, contactId, Math.Clamp(take, 1, 100), cancellationToken);
        return logs.Select(l => new CollectionReminderLogDto
        {
            Id = l.Id,
            ContactId = l.ContactId,
            InstallmentId = l.InstallmentId,
            Channel = ChannelText(l.Channel),
            Status = l.Status.ToString().ToLowerInvariant(),
            BlockReason = l.BlockReason,
            MessageText = l.MessageText,
            Amount = l.Amount,
            DueDate = l.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Mode = l.Mode,
            ConfirmedByOwner = l.ConfirmedByOwner,
            CreatedAt = l.CreatedAt
        }).ToList();
    }

    // ───────────────────────── webhook: ربط العميل وSTOP ─────────────────────────

    public async Task<string> HandleCustomerStartAsync(
        long chatId, string? username, string token, CancellationToken cancellationToken = default)
    {
        var entity = string.IsNullOrWhiteSpace(token)
            ? null
            : await _unitOfWork.CollectionReminders
                .GetCustomerLinkTokenByHashAsync(HashToken(token.Trim()), cancellationToken);

        if (entity == null || !entity.IsUsable(DateTime.UtcNow))
        {
            // ما بنفرقش بين غلط/منتهي/مستخدم قبل كده — رسالة واحدة
            await _telegramSender.SendMessageAsync(
                chatId,
                "لينك الربط ده غلط أو انتهت صلاحيته أو اتستخدم قبل كده. اطلب لينك جديد من المحل وحاول تاني.",
                cancellationToken);
            return "customer_link_invalid";
        }

        var contact = await _unitOfWork.Contacts
            .GetByIdAsync(entity.ContactId, entity.OwnerUserId, cancellationToken);
        if (contact == null)
        {
            await _telegramSender.SendMessageAsync(
                chatId,
                "لينك الربط ده مش صالح دلوقتي. اطلب لينك جديد من المحل.",
                cancellationToken);
            return "customer_link_invalid";
        }

        // نفس المحادثة مربوطة بعميل تاني عند نفس المحل: نرفض بدل ما تذكيرات
        // عميل تروح لشخص تاني — والتوكن ما بيتحرقش عشان يقدر يتصلح من المحل
        var chatLinks = await _unitOfWork.CollectionReminders
            .GetCustomerLinksByChatIdAsync(chatId, cancellationToken);
        if (chatLinks.Any(l => l.OwnerUserId == entity.OwnerUserId
                               && l.ContactId != entity.ContactId
                               && l.IsConsentActive))
        {
            await _telegramSender.SendMessageAsync(
                chatId,
                "المحادثة دي مربوطة بعميل تاني عند نفس المحل، فمش هنربطها بعميل تاني. كلّم المحل يظبط الربط.",
                cancellationToken);
            return "customer_link_conflict";
        }

        var existing = await _unitOfWork.CollectionReminders
            .GetCustomerLinkByContactAsync(entity.OwnerUserId, entity.ContactId, cancellationToken);
        if (existing == null)
        {
            await _unitOfWork.CollectionReminders.AddCustomerLinkAsync(
                ContactTelegramLink.Create(entity.OwnerUserId, entity.ContactId, chatId, username),
                cancellationToken);
        }
        else
        {
            existing.GrantConsent(chatId, username);
            _unitOfWork.CollectionReminders.UpdateCustomerLink(existing);
        }

        entity.MarkUsed();
        _unitOfWork.CollectionReminders.UpdateCustomerLinkToken(entity);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var shopName = await ResolveShopNameAsync(entity.OwnerUserId, cancellationToken);
        await _telegramSender.SendMessageAsync(
            chatId,
            $"أهلاً {contact.Name} 👋 اتربط حسابك بميزان، وهنبعتلك هنا تذكيرات أقساطك عند {shopName} بس.\n" +
            "لو مش عاوز تذكيرات، ابعت STOP في أي وقت وهنوقف فوراً.",
            cancellationToken);

        _logger.LogInformation(
            "Customer telegram link consented: owner {OwnerUserId} contact {ContactId}",
            entity.OwnerUserId, entity.ContactId);
        return "customer_linked";
    }

    public async Task<bool> HandleStopAsync(long chatId, CancellationToken cancellationToken = default)
    {
        var links = await _unitOfWork.CollectionReminders
            .GetCustomerLinksByChatIdAsync(chatId, cancellationToken);
        if (links.Count == 0)
            return false;

        var revokedAny = false;
        foreach (var link in links)
        {
            if (link.RevokeConsent("stop"))
            {
                _unitOfWork.CollectionReminders.UpdateCustomerLink(link);
                revokedAny = true;
            }
        }

        if (revokedAny)
            await _unitOfWork.SaveChangesAsync(cancellationToken);

        await _telegramSender.SendMessageAsync(
            chatId,
            revokedAny
                ? "تمام، وقفنا تذكيرات الأقساط على تيليجرام فوراً ✅ لو حبيت ترجعها اطلب لينك ربط جديد من المحل."
                : "تذكيرات الأقساط واقفة أصلاً على المحادثة دي ✅",
            cancellationToken);
        return true;
    }

    public async Task<bool> HasActiveCustomerLinkAsync(
        long chatId, CancellationToken cancellationToken = default)
    {
        var links = await _unitOfWork.CollectionReminders
            .GetCustomerLinksByChatIdAsync(chatId, cancellationToken);
        return links.Any(l => l.IsConsentActive);
    }

    // ───────────────────────── التقييم والتحقق ─────────────────────────

    private class Evaluation
    {
        public required Contact Contact { get; init; }
        public required string RequestedChannel { get; init; }
        public required AgentMode Mode { get; init; }
        public string ModeText => Mode == AgentMode.Autopilot ? "autopilot" : "assistant";
        public Installment? Installment { get; init; }
        public DateTime? DueLocal { get; init; }
        public int? DaysOverdue { get; init; }
        public string? Stage { get; init; }
        public string? MessageText { get; init; }
        public required string ShopName { get; init; }
        public required List<ReminderCheckDto> Checks { get; init; }
        public string? GlobalBlockReason { get; init; }
        public string? TelegramBlockReason { get; init; }
        public string? EmailBlockReason { get; init; }
        public ReminderChannel PreferredChannel { get; init; }
        public bool RequiresConfirmation { get; init; }
        public bool SentToday { get; init; }
    }

    private async Task<Evaluation> EvaluateAsync(
        Guid userId,
        Guid contactId,
        ReminderDispatchRequest request,
        bool confirmed,
        CancellationToken cancellationToken)
    {
        var requestedChannel = (request.Channel ?? "auto").Trim().ToLowerInvariant();
        if (requestedChannel is not ("auto" or "telegram" or "email"))
            throw new BadRequestException("القناة لازم تكون auto أو telegram أو email.");

        var contact = await LoadContactAsync(userId, contactId, cancellationToken);
        var settings = await _unitOfWork.AgentSettings.GetByOwnerAsync(userId, cancellationToken);
        var mode = settings?.Mode ?? AgentMode.Assistant;
        var link = await _unitOfWork.CollectionReminders
            .GetCustomerLinkByContactAsync(userId, contactId, cancellationToken);
        var shopName = await ResolveShopNameAsync(userId, cancellationToken);

        var normalizedPhone = EgyptianPhone.TryNormalize(contact.PhoneNumber);
        var phoneReason = normalizedPhone != null
            ? null
            : string.IsNullOrWhiteSpace(contact.PhoneNumber) ? "missing_phone" : "invalid_phone";

        var doNotContact = DoNotContactList.Contains(
            DoNotContactList.Parse(settings), contact.Name, normalizedPhone, contact.PhoneNumber);

        // إلغاء موافقة صريح (STOP/صاحب المحل) بيوقف كل القنوات،
        // أما عميل لسه ما ربطش أصلاً فالإيميل يقدر يشتغل كقناة موازية
        var consentRevoked = link is { IsConsentActive: false, ConsentRevokedAt: not null };

        var telegramReason =
            !IsTelegramEnabled ? "telegram_disabled"
            : link == null ? "telegram_not_linked"
            : consentRevoked ? "consent_revoked"
            : !link.IsConsentActive ? "telegram_consent_missing"
            : null;

        var emailReason =
            string.IsNullOrWhiteSpace(contact.ContactEmail) ? "email_missing"
            : !EmailAddress.IsValidShape(contact.ContactEmail) ? "email_invalid"
            : null;

        // القسط: بعينه أو أقدم قسط مفتوح
        Installment? installment = null;
        string? installmentReason = null;
        if (request.InstallmentId.HasValue)
        {
            installment = await _unitOfWork.Installments
                .GetByIdAsync(request.InstallmentId.Value, cancellationToken);
            if (installment?.Transaction == null
                || installment.Transaction.OwnerUserId != userId)
                throw new NotFoundException("القسط غير موجود");
            if (installment.Transaction.ContactId != contactId)
                throw new BadRequestException("القسط ده مش بتاع العميل ده.");
            if (!installment.Transaction.IsActive
                || installment.Status is InstallmentStatus.Paid or InstallmentStatus.Voided)
                installmentReason = "installment_not_open";
        }
        else
        {
            var open = await _unitOfWork.Installments
                .GetOpenByContactAsync(userId, contactId, 1, cancellationToken);
            installment = open.FirstOrDefault();
            if (installment == null)
                installmentReason = "no_open_installment";
        }

        var today = EgyptTime.TodayLocal().Date;
        DateTime? dueLocal = installment == null ? null : EgyptTime.ToLocalDate(installment.DueDate);
        int? daysOverdue = dueLocal == null ? null : (today - dueLocal.Value.Date).Days;
        var stage = daysOverdue switch
        {
            null => null,
            <= 0 => "upcoming",
            <= 7 => "gentle",
            <= 30 => "firm",
            _ => "escalated"
        };

        // حد مرة في اليوم (بتوقيت مصر) — إعادة الإرسال بتأكيد صاحب المحل بس
        var recentLogs = await _unitOfWork.CollectionReminders
            .GetReminderLogsAsync(userId, contactId, 200, cancellationToken);
        var sentToday = recentLogs.Any(l =>
            l.Status == ReminderSendStatus.Sent
            && EgyptTime.ToLocalDate(l.CreatedAt) == today);

        var globalReason =
            !contact.IsActive ? "contact_inactive"
            : phoneReason
            ?? (doNotContact ? "do_not_contact" : null)
            ?? (consentRevoked ? "consent_revoked" : null)
            ?? installmentReason;

        var preferred = ReminderChannel.None;
        if (globalReason == null)
        {
            preferred = requestedChannel switch
            {
                "telegram" => telegramReason == null ? ReminderChannel.Telegram : ReminderChannel.None,
                "email" => emailReason == null ? ReminderChannel.Email : ReminderChannel.None,
                _ => telegramReason == null
                    ? ReminderChannel.Telegram
                    : emailReason == null ? ReminderChannel.Email : ReminderChannel.None
            };
        }

        var requiresConfirmation = preferred != ReminderChannel.None
            && (mode == AgentMode.Assistant || stage == "escalated" || sentToday);

        var checks = new List<ReminderCheckDto>
        {
            Check("valid_phone", phoneReason == null,
                phoneReason == null
                    ? $"رقم مصري صحيح: {normalizedPhone}"
                    : ReasonMessage(phoneReason)),
            Check("telegram_linked", link != null,
                link != null ? "العميل مربوط بتيليجرام (داس Start قبل كده)." : ReasonMessage("telegram_not_linked")),
            Check("telegram_consent", link?.IsConsentActive == true,
                link?.IsConsentActive == true
                    ? "موافقة تيليجرام فعالة."
                    : ReasonMessage(consentRevoked ? "consent_revoked" : "telegram_consent_missing")),
            Check("telegram_enabled", IsTelegramEnabled,
                IsTelegramEnabled ? "تيليجرام مفعّل على السيرفر." : ReasonMessage("telegram_disabled")),
            Check("email_available", emailReason == null,
                emailReason == null ? $"إيميل صحيح الشكل: {contact.ContactEmail}" : ReasonMessage(emailReason)),
            Check("do_not_contact", !doNotContact,
                doNotContact ? ReasonMessage("do_not_contact") : "العميل مش في قائمة منع التواصل."),
            Check("open_installment", installmentReason == null,
                installmentReason == null
                    ? $"قسط مفتوح {FormatAmount(installment!.Amount)} جنيه مستحق {dueLocal:yyyy-MM-dd}."
                    : ReasonMessage(installmentReason)),
            Check("not_reminded_today", !sentToday,
                sentToday
                    ? "العميل اتذكّر النهارده خلاص — إرسال تاني محتاج تأكيدك."
                    : "لسه ما اتبعتش تذكير للعميل النهارده.")
        };

        return new Evaluation
        {
            Contact = contact,
            RequestedChannel = requestedChannel,
            Mode = mode,
            Installment = installment,
            DueLocal = dueLocal,
            DaysOverdue = daysOverdue,
            Stage = stage,
            MessageText = installment == null || installmentReason != null
                ? null
                : BuildMessage(contact.Name, shopName, installment.Amount, dueLocal!.Value, daysOverdue!.Value, stage!),
            ShopName = shopName,
            Checks = checks,
            GlobalBlockReason = globalReason,
            TelegramBlockReason = telegramReason,
            EmailBlockReason = emailReason,
            PreferredChannel = preferred,
            RequiresConfirmation = requiresConfirmation,
            SentToday = sentToday
        };
    }

    private async Task<bool> TrySendAsync(
        Evaluation evaluation, ReminderChannel channel, CancellationToken cancellationToken)
    {
        try
        {
            if (channel == ReminderChannel.Telegram)
            {
                var link = await _unitOfWork.CollectionReminders.GetCustomerLinkByContactAsync(
                    evaluation.Contact.OwnerUserId, evaluation.Contact.Id, cancellationToken);
                if (link == null || !link.IsConsentActive || evaluation.MessageText == null)
                    return false;
                return await _telegramSender.SendMessageAsync(
                    link.ChatId, evaluation.MessageText, cancellationToken);
            }

            if (channel == ReminderChannel.Email)
            {
                return await _emailService.SendInstallmentReminderToContactEmailAsync(
                    evaluation.Contact.ContactEmail!,
                    evaluation.Contact.Name,
                    evaluation.ShopName,
                    evaluation.Installment!.Amount,
                    evaluation.DueLocal!.Value,
                    -(evaluation.DaysOverdue ?? 0),
                    cancellationToken);
            }

            return false;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Collection reminder send failed on {Channel}", channel);
            return false;
        }
    }

    // ───────────────────────── مساعدات ─────────────────────────

    private async Task<Contact> LoadContactAsync(
        Guid userId, Guid contactId, CancellationToken cancellationToken)
    {
        return await _unitOfWork.Contacts.GetByIdAsync(contactId, userId, cancellationToken)
               ?? throw new NotFoundException("العميل غير موجود");
    }

    private async Task<CustomerChannelStatusResponse> BuildStatusAsync(
        Guid userId, Contact contact, CancellationToken cancellationToken)
    {
        var settings = await _unitOfWork.AgentSettings.GetByOwnerAsync(userId, cancellationToken);
        var link = await _unitOfWork.CollectionReminders
            .GetCustomerLinkByContactAsync(userId, contact.Id, cancellationToken);

        var normalizedPhone = EgyptianPhone.TryNormalize(contact.PhoneNumber);
        var hasValidPhone = normalizedPhone != null;
        var hasValidEmail = EmailAddress.IsValidShape(contact.ContactEmail);
        var doNotContact = DoNotContactList.Contains(
            DoNotContactList.Parse(settings), contact.Name, normalizedPhone, contact.PhoneNumber);
        var consentRevoked = link is { IsConsentActive: false, ConsentRevokedAt: not null };

        var blockReasons = new List<string>();
        if (!hasValidPhone)
            blockReasons.Add(string.IsNullOrWhiteSpace(contact.PhoneNumber) ? "missing_phone" : "invalid_phone");
        if (doNotContact)
            blockReasons.Add("do_not_contact");
        if (consentRevoked)
            blockReasons.Add("consent_revoked");
        if (!IsTelegramEnabled)
            blockReasons.Add("telegram_disabled");
        else if (link == null)
            blockReasons.Add("telegram_not_linked");
        else if (!link.IsConsentActive && !consentRevoked)
            blockReasons.Add("telegram_consent_missing");
        if (string.IsNullOrWhiteSpace(contact.ContactEmail))
            blockReasons.Add("email_missing");
        else if (!hasValidEmail)
            blockReasons.Add("email_invalid");

        return new CustomerChannelStatusResponse
        {
            ContactId = contact.Id,
            ContactName = contact.Name,
            PhoneNumber = contact.PhoneNumber,
            HasValidPhone = hasValidPhone,
            Email = contact.ContactEmail,
            HasValidEmail = hasValidEmail,
            TelegramEnabled = IsTelegramEnabled,
            IsTelegramLinked = link != null,
            TelegramUsername = link?.Username,
            LinkedAt = link?.LinkedAt,
            ConsentActive = link?.IsConsentActive == true,
            ConsentGrantedAt = link?.ConsentGrantedAt,
            ConsentRevokedAt = link?.ConsentRevokedAt,
            DoNotContact = doNotContact,
            CanSendTelegram = hasValidPhone && !doNotContact && IsTelegramEnabled
                              && link?.IsConsentActive == true,
            CanSendEmail = hasValidPhone && !doNotContact && hasValidEmail && !consentRevoked,
            BlockReasons = blockReasons
        };
    }

    private async Task<string> ResolveShopNameAsync(Guid userId, CancellationToken cancellationToken)
    {
        var shop = await _unitOfWork.Shops.GetByOwnerIdAsync(userId, cancellationToken);
        if (!string.IsNullOrWhiteSpace(shop?.ShopName))
            return shop.ShopName;

        var owner = await _unitOfWork.Users.GetByIdAsync(userId, cancellationToken);
        var ownerName = owner == null ? null : $"{owner.FirstName} {owner.LastName}".Trim();
        return string.IsNullOrWhiteSpace(ownerName) ? "ميزان" : ownerName;
    }

    private static ReminderDispatchResponse ToResponse(Evaluation evaluation, bool isPreview)
    {
        var status =
            evaluation.GlobalBlockReason != null || evaluation.PreferredChannel == ReminderChannel.None
                ? "blocked"
                : evaluation.RequiresConfirmation
                    ? "needs_confirmation"
                    : isPreview ? "ready" : "sent";

        return new ReminderDispatchResponse
        {
            ContactId = evaluation.Contact.Id,
            ContactName = evaluation.Contact.Name,
            InstallmentId = evaluation.Installment?.Id,
            Amount = evaluation.Installment?.Amount,
            DueDate = evaluation.DueLocal?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DaysOverdue = evaluation.DaysOverdue,
            Stage = evaluation.Stage,
            Mode = evaluation.ModeText,
            Status = status,
            Channel = ChannelText(evaluation.PreferredChannel),
            RequiresConfirmation = evaluation.RequiresConfirmation,
            MessageText = evaluation.MessageText,
            Checks = evaluation.Checks,
            Summary = status switch
            {
                "ready" => "جاهز للإرسال ضمن حدود الطيار الآلي.",
                "needs_confirmation" => evaluation.Mode == AgentMode.Assistant
                    ? "وضع المساعد: راجع الرسالة وأكّد الإرسال الأول."
                    : "الإرسال محتاج تأكيدك (تصعيد أو تذكير تاني في نفس اليوم).",
                _ => ReasonMessage(evaluation.GlobalBlockReason
                    ?? (evaluation.RequestedChannel == "email"
                        ? evaluation.EmailBlockReason
                        : evaluation.TelegramBlockReason ?? evaluation.EmailBlockReason))
            }
        };
    }

    private static string BuildMessage(
        string contactName, string shopName, decimal amount,
        DateTime dueLocal, int daysOverdue, string stage)
    {
        var amountText = FormatAmount(amount);
        var dueText = dueLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var body = stage switch
        {
            "upcoming" =>
                $"فكرناك من {shopName} إن عليك قسط {amountText} جنيه مستحق يوم {dueText}.",
            "gentle" =>
                $"فكرناك من {shopName} إن عليك قسط {amountText} جنيه كان مستحق يوم {dueText} (من {daysOverdue} يوم). تقدر تسدده النهارده؟",
            "firm" =>
                $"لسه عليك قسط {amountText} جنيه لصالح {shopName} متأخر {daysOverdue} يوم (كان مستحق {dueText}). من فضلك حدد معاد سداد واضح النهارده.",
            _ =>
                $"القسط المتأخر لصالح {shopName} بقى {amountText} جنيه وبقاله {daysOverdue} يوم (كان مستحق {dueText}). محتاجين نسوي الحساب فوراً — كلّم المحل النهارده عشان نتفق."
        };

        return $"أهلاً {contactName} 👋\n{body}\nلو سددت خلاص تجاهل الرسالة. لإيقاف التذكيرات ابعت STOP.";
    }

    private static string FormatAmount(decimal amount) =>
        amount.ToString("#,##0.##", CultureInfo.InvariantCulture);

    private static ReminderCheckDto Check(string key, bool ok, string message) =>
        new() { Key = key, Ok = ok, Message = message };

    private static string ChannelText(ReminderChannel channel) => channel switch
    {
        ReminderChannel.Telegram => "telegram",
        ReminderChannel.Email => "email",
        _ => "none"
    };

    internal static string ReasonMessage(string? reason) => reason switch
    {
        "missing_phone" => "العميل مش حاطط رقم موبايل — من غير رقم مفيش تذكير أبداً. ضيف رقمه الأول.",
        "invalid_phone" => "رقم العميل مش رقم موبايل مصري صحيح (11 رقم بيبدأ بـ 010 أو 011 أو 012 أو 015) — صححه الأول.",
        "telegram_disabled" => "تيليجرام مش مفعّل على السيرفر.",
        "telegram_not_linked" => "العميل لسه ما ربطش تيليجرام — ابعتله لينك/QR الربط يدوس Start مرة واحدة، البوت ما يقدرش يبعت برقم التليفون لوحده.",
        "telegram_consent_missing" => "مفيش موافقة فعالة من العميل على تذكيرات تيليجرام — لازم يربط من اللينك ويدوس Start.",
        "consent_revoked" => "العميل لغى موافقته (STOP أو إلغاء منك) — كل التذكيرات واقفة لحد ما يربط من جديد بلينك جديد.",
        "email_missing" => "العميل مش حاطط إيميل.",
        "email_invalid" => "إيميل العميل مش صحيح الشكل — صححه الأول.",
        "do_not_contact" => "العميل في قائمة منع التواصل — مش هنبعتله.",
        "contact_inactive" => "العميل مش نشط — مش هنبعتله تذكير.",
        "no_open_installment" => "العميل مفيش عنده قسط مفتوح نذكّره بيه.",
        "installment_not_open" => "القسط ده مدفوع أو ملغي — مفيش تذكير ليه.",
        "confirmation_required" => "الإرسال محتاج تأكيد صاحب المحل الأول.",
        "send_failed" => "الإرسال فشل من ناحية القناة — حاول تاني أو راجع إعداداتها.",
        _ => "مش هنقدر نبعت التذكير دلوقتي."
    };

    [GeneratedRegex(@"^[A-Za-z0-9_]{5,32}$")]
    private static partial Regex BotUsernameRegex();

    private static string? NormalizeBotUsername(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var username = raw.Trim().TrimStart('@');
        return BotUsernameRegex().IsMatch(username) ? username : null;
    }

    private static string GenerateCustomerToken()
    {
        // 24 بايت عشوائي = 32 حرف base64url، والبادئة c_ بتميزه عن كود صاحب المحل.
        // حروف /start المسموحة في تيليجرام: A-Za-z0-9_- وبحد أقصى 64 حرف.
        var bytes = RandomNumberGenerator.GetBytes(24);
        var body = Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        return ICustomerReminderService.CustomerTokenPrefix + body;
    }

    private static string HashToken(string token)
    {
        // التوكن حساس لحالة الحروف — بيتهاش زي ما هو من غير تطبيع
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(hash);
    }
}
