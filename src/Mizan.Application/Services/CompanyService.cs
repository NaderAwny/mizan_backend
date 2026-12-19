using System.Text.Json;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Company;
using Mizan.Application.DTOs.CompanyFlow;
using Mizan.Application.Interfaces;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Exceptions;
using Mizan.Core.Interfaces;
using Mizan.Core.Time;

namespace Mizan.Application.Services;

/// <summary>
/// شركة ميزان: لوحة صادقة من السجل، موافقات، اقتراحات من بيانات حقيقية، قوالب، تحويلات.
/// لا فلوس تُسجَّل إلا بضغط صاحب المحل على الموافقة، والموافقة idempotent.
/// </summary>
public class CompanyService : ICompanyService
{
    private readonly ICompanyRepository _repo;
    private readonly ICompanyFlowRepository _flowRepo;
    private readonly IPushNotificationService? _push;
    private readonly TelegramOptions _telegram;
    private readonly WebPushOptions _webPush;

    public CompanyService(
        ICompanyRepository repo,
        ICompanyFlowRepository flowRepo,
        IOptions<TelegramOptions> telegram,
        IOptions<WebPushOptions> webPush,
        IPushNotificationService? push = null)
    {
        _repo = repo;
        _flowRepo = flowRepo;
        _telegram = telegram.Value;
        _webPush = webPush.Value;
        _push = push;
    }

    public async Task<CompanyDashboardDto> GetDashboardAsync(Guid ownerUserId, CancellationToken ct = default)
    {
        var flow = await _flowRepo.GetByOwnerAsync(ownerUserId, ct);
        var todayLocal = EgyptTime.TodayLocal();
        var monthStartLocal = new DateTime(todayLocal.Year, todayLocal.Month, 1);
        var (monthFromUtc, _) = EgyptTime.LocalDateRangeToUtc(monthStartLocal, monthStartLocal);
        var (_, monthToUtc) = EgyptTime.LocalDateRangeToUtc(todayLocal, todayLocal);
        var (collected, collectedCount) = await _repo.CollectedAsync(ownerUserId, monthFromUtc, monthToUtc, ct);
        var pending = await _repo.PendingApprovalsCountAsync(ownerUserId, ct);
        var promisesTomorrow = await _repo.PromisesOnDateCountAsync(ownerUserId, todayLocal.AddDays(1), ct);
        var last = await _repo.LastActivityAsync(ownerUserId, ct);
        var stats = await _repo.GetStatsAsync(ownerUserId, DateTime.UtcNow, ct);
        var ownerTelegram = await _repo.GetTelegramLinkAsync(ownerUserId, null, ct);

        var nodeTypes = flow == null
            ? new HashSet<string>()
            : CompanyFlowChatLogic.NodeTypes(flow.DefinitionJson);

        return new CompanyDashboardDto
        {
            IsActive = flow?.Enabled ?? false,
            CollectedThisMonth = collected,
            CollectedInstallmentsCount = collectedCount,
            PendingApprovalsCount = pending,
            PromisesTomorrowCount = promisesTomorrow,
            LastActivity = last == null ? null : ToDto(last),
            Channels = new List<CompanyChannelDto>
            {
                new()
                {
                    Key = "customer_card", Name = "كارت العميل",
                    Configured = _webPush.Configured,
                    Active = nodeTypes.Contains("customer_card") && stats.CardLinksCount > 0,
                    Note = _webPush.Configured
                        ? $"{stats.CardLinksCount} كارت مرتبط"
                        : "إشعارات الويب غير مهيأة (VAPID) — الكارت يفتح ويرد، لكن بلا Push"
                },
                new()
                {
                    Key = "telegram", Name = "Telegram",
                    Configured = !string.IsNullOrWhiteSpace(_telegram.BotToken),
                    Active = nodeTypes.Contains("telegram") && stats.TelegramLinkedCount > 0,
                    Note = string.IsNullOrWhiteSpace(_telegram.BotToken)
                        ? "بوت Telegram غير مهيأ بعد"
                        : ownerTelegram?.IsLinked == true ? "حسابك مرتبط" : "اربط حسابك من زر Telegram"
                },
                new()
                {
                    Key = "gmail_notify", Name = "إيميل",
                    Configured = true,
                    Active = nodeTypes.Contains("gmail_notify"),
                    Note = "يُرسل فقط لمن عنده إيميل مسجل"
                },
                new()
                {
                    Key = "owner_push", Name = "إشعارات التطبيق",
                    Configured = _push != null,
                    Active = true,
                    Note = "تنبيهات الموافقات والوعود لصاحب المحل"
                }
            }
        };
    }

    public async Task<IReadOnlyList<CompanyActivityDto>> GetActivityAsync(Guid ownerUserId, int take = 50, CancellationToken ct = default)
    {
        var rows = await _repo.ListActivityAsync(ownerUserId, Math.Clamp(take, 1, 200), ct);
        return rows.Select(ToDto).ToList();
    }

    public async Task<IReadOnlyList<CompanyApprovalDto>> GetApprovalsAsync(Guid ownerUserId, string? status = null, CancellationToken ct = default)
    {
        var rows = await _repo.ListApprovalsAsync(ownerUserId, status, 100, ct);
        return rows.Select(a => ToDto(a, null)).ToList();
    }

    public async Task<CompanyApprovalDto> ApproveAsync(Guid ownerUserId, Guid approvalId, CancellationToken ct = default)
    {
        var approval = await _repo.GetApprovalAsync(ownerUserId, approvalId, ct)
            ?? throw new NotFoundException("طلب الموافقة غير موجود");

        if (approval.Status == "approved")
            return ToDto(approval, "اتسجلت قبل كده — مفيش تسجيل مكرر");
        if (approval.Status == "rejected")
            throw new DomainException("الطلب ده اترفض قبل كده");

        // تسجيل الفلوس بضغط صاحب المحل فقط، وبمنطق أقساط آمن:
        // قسط محدد غير مدفوع يُعلَّم مدفوعًا؛ إن كان مدفوعًا أصلًا لا نكرر.
        string? note = null;
        if (approval.InstallmentId.HasValue)
        {
            var row = await _repo.GetInstallmentAsync(ownerUserId, approval.InstallmentId.Value, ct);
            if (row == null)
                throw new DomainException("القسط المرتبط بالطلب غير موجود");
            if (row.Status == InstallmentStatus.Paid)
            {
                note = "القسط كان متسجل مدفوع أصلًا — لم نكرر التسجيل";
            }
            else if (row.Status == InstallmentStatus.Voided)
            {
                throw new DomainException("القسط ملغي ولا يمكن تسجيل دفعه");
            }
            else
            {
                var entity = await _repo.GetInstallmentEntityAsync(approval.InstallmentId.Value, ct)
                    ?? throw new DomainException("القسط المرتبط بالطلب غير موجود");
                entity.MarkAsPaid();
                foreach (var promise in await _repo.ActivePromisesAsync(ownerUserId, ct))
                {
                    if (promise.InstallmentId == approval.InstallmentId)
                        promise.SetStatus("kept");
                }
            }
        }
        else
        {
            note = "اتسجلت الموافقة في نتيجة الشركة دون ربطها بقسط محدد";
        }

        approval.Decide(approve: true);
        await _repo.AddActivityAsync(CompanyActivity.Create(ownerUserId, "approval_approved",
            "وافقت على تسجيل فلوس",
            $"{approval.ContactName}: {approval.Amount:0.##} جنيه اتسجلت بموافقتك.",
            approval.ContactId, approval.InstallmentId, approval.Amount), ct);
        await _repo.SaveChangesAsync(ct);
        return ToDto(approval, note);
    }

    public async Task<CompanyApprovalDto> RejectAsync(Guid ownerUserId, Guid approvalId, CancellationToken ct = default)
    {
        var approval = await _repo.GetApprovalAsync(ownerUserId, approvalId, ct)
            ?? throw new NotFoundException("طلب الموافقة غير موجود");
        if (approval.Decide(approve: false))
        {
            await _repo.AddActivityAsync(CompanyActivity.Create(ownerUserId, "approval_rejected",
                "رفضت طلب تسجيل",
                $"{approval.ContactName}: {approval.Amount:0.##} جنيه لم تُسجَّل.",
                approval.ContactId, approval.InstallmentId, approval.Amount), ct);
            await _repo.SaveChangesAsync(ct);
        }
        return ToDto(approval, approval.Status == "approved" ? "كان اتوافق عليه قبل كده" : null);
    }

    public async Task<CompanyDashboardDto> StopAllAsync(Guid ownerUserId, CancellationToken ct = default)
    {
        var flow = await _flowRepo.GetByOwnerAsync(ownerUserId, ct);
        if (flow != null && flow.Enabled)
        {
            flow.SetEnabled(false);
            await _repo.AddActivityAsync(CompanyActivity.Create(ownerUserId, "company_stopped",
                "وقفت الشركة", "الشركة واقفة دلوقتي ومش هتبعت حاجة لحد ما تشغّلها."), ct);
            await _repo.SaveChangesAsync(ct);
        }
        return await GetDashboardAsync(ownerUserId, ct);
    }

    public async Task<CompanyDashboardDto> StartAsync(Guid ownerUserId, CancellationToken ct = default)
    {
        var flow = await _flowRepo.GetByOwnerAsync(ownerUserId, ct);
        if (flow == null)
        {
            flow = CompanyFlow.Create(ownerUserId, "حصّل فلوسي", true,
                CompanyFlowTemplates.BuildDefinitionJson("collect-overdue"));
            await _flowRepo.AddAsync(flow, ct);
        }
        else if (!flow.Enabled)
        {
            flow.SetEnabled(true);
        }
        await _repo.AddActivityAsync(CompanyActivity.Create(ownerUserId, "company_started",
            "شغّلت الشركة", "الشركة شغالة في الخلفية ضمن قواعد ساعات الشغل وحد الرسائل."), ct);
        await _repo.SaveChangesAsync(ct);
        return await GetDashboardAsync(ownerUserId, ct);
    }

    public async Task<IReadOnlyList<CompanySuggestionDto>> GetSuggestionsAsync(Guid ownerUserId, CancellationToken ct = default)
    {
        var stats = await _repo.GetStatsAsync(ownerUserId, DateTime.UtcNow, ct);
        var flow = await _flowRepo.GetByOwnerAsync(ownerUserId, ct);
        var nodeTypes = flow == null ? new HashSet<string>() : CompanyFlowChatLogic.NodeTypes(flow.DefinitionJson);
        var states = (await _repo.SuggestionStatesAsync(ownerUserId, ct))
            .ToDictionary(s => s.SuggestionKey, s => s.Status);

        var suggestions = new List<CompanySuggestionDto>();
        void Add(CompanySuggestionDto s)
        {
            if (!states.ContainsKey(s.Id)) suggestions.Add(s);
        }

        if (stats.OverdueCount > 0 && !nodeTypes.Contains("customer_card"))
            Add(new CompanySuggestionDto
            {
                Id = "add-customer-card", NodeType = "customer_card",
                Title = "ضيف كارت العميل للفلو",
                Description = "إشعار مجاني للعميل ورد بدوسة واحدة: هدفع بكرة / دفعت / عندي ظرف",
                Reason = $"عندك {stats.OverdueCount} قسط متأخر بإجمالي {stats.OverdueAmount:0.##} جنيه"
            });
        if (stats.OverdueCount > 0 && !nodeTypes.Contains("telegram"))
            Add(new CompanySuggestionDto
            {
                Id = "add-telegram", NodeType = "telegram",
                Title = "ضيف Telegram كقناة مساعدة",
                Description = "لمن يربط البوت مرة واحدة بـ Start",
                Reason = $"عندك {stats.OverdueCount} قسط متأخر يحتاج متابعة"
            });
        if (!nodeTypes.Contains("owner_approval") && stats.OverdueCount > 0)
            Add(new CompanySuggestionDto
            {
                Id = "add-owner-approval", NodeType = "owner_approval",
                Title = "ضيف خطوة موافقتك قبل تسجيل الفلوس",
                Description = "لا فلوس تُسجَّل إلا بضغطتك",
                Reason = "حماية أساسية قبل أي تحصيل"
            });
        if (stats.DueSoonCount > 0 && !nodeTypes.Contains("wait_followup"))
            Add(new CompanySuggestionDto
            {
                Id = "add-followup", NodeType = "wait_followup",
                Title = "ضيف متابعة هادية بعد التذكير",
                Description = "انتظار ثم متابعة دون إزعاج",
                Reason = $"عندك {stats.DueSoonCount} قسط ميعاده قرب"
            });
        if (stats.MissingPhoneCount + stats.MissingEmailCount > 0)
            Add(new CompanySuggestionDto
            {
                Id = "complete-missing-data", NodeType = "gmail_notify",
                Title = "كمّل بيانات العملاء الناقصة",
                Description = "الشركة لا ترسل لمن بياناته ناقصة وتنبهك بدل الإرسال",
                Reason = $"{stats.MissingPhoneCount} عميل بلا موبايل و{stats.MissingEmailCount} بلا إيميل"
            });
        if (stats.InactiveContactsCount > 0)
            Add(new CompanySuggestionDto
            {
                Id = "revive-inactive", NodeType = "customer_card",
                Title = "رجّع العملاء النايمين برسالة ودّية",
                Description = "قالب «رجّع العملاء النايمين» على نفس المحرك",
                Reason = $"{stats.InactiveContactsCount} عميل ما اشتراش من أكثر من 60 يوم"
            });

        return suggestions;
    }

    public async Task<AcceptSuggestionResponse> AcceptSuggestionAsync(Guid ownerUserId, string suggestionId, CancellationToken ct = default)
    {
        var suggestion = (await GetSuggestionsAsync(ownerUserId, ct)).FirstOrDefault(s => s.Id == suggestionId)
            ?? throw new NotFoundException("الاقتراح غير موجود أو اتعاملت معاه قبل كده");

        var flow = await _flowRepo.GetByOwnerAsync(ownerUserId, ct);
        var definitionJson = flow?.DefinitionJson ?? CompanyFlowTemplates.BuildDefinitionJson("collect-overdue");
        var root = CompanyFlowChatLogic.ParseRoot(definitionJson);
        var present = CompanyFlowChatLogic.NodeTypes(definitionJson);
        if (!present.Contains(suggestion.NodeType))
            CompanyFlowChatLogic.AddNode(root, suggestion.NodeType);
        var newJson = root.ToJsonString();
        CompanyFlowService.ValidateDefinition(newJson);

        if (flow == null)
        {
            flow = CompanyFlow.Create(ownerUserId, "حصّل فلوسي", false, newJson);
            await _flowRepo.AddAsync(flow, ct);
        }
        else
        {
            flow.Update(flow.Name, flow.Enabled, newJson);
        }

        await UpsertSuggestionStateAsync(ownerUserId, suggestionId, "accepted", ct);
        await _repo.AddActivityAsync(CompanyActivity.Create(ownerUserId, "suggestion_accepted",
            "قبلت اقتراح المدرب", suggestion.Title), ct);
        await _repo.SaveChangesAsync(ct);

        return new AcceptSuggestionResponse
        {
            Suggestion = suggestion,
            Flow = CompanyFlowService.ToDto(flow)
        };
    }

    public async Task DismissSuggestionAsync(Guid ownerUserId, string suggestionId, CancellationToken ct = default)
    {
        await UpsertSuggestionStateAsync(ownerUserId, suggestionId, "dismissed", ct);
        await _repo.SaveChangesAsync(ct);
    }

    public IReadOnlyList<CompanyTemplateDto> GetTemplates()
        => CompanyFlowTemplates.All.Select(t =>
        {
            var json = CompanyFlowTemplates.BuildDefinitionJson(t.Id);
            using var doc = JsonDocument.Parse(json);
            return new CompanyTemplateDto
            {
                Id = t.Id, Name = t.Name, Description = t.Description,
                Flow = doc.RootElement.Clone(), FlowJson = json
            };
        }).ToList();

    public async Task<CompanyApprovalDto> CreateTransferAsync(Guid ownerUserId, CreateTransferRequest request, CancellationToken ct = default)
    {
        if (request.Amount <= 0 || request.Amount > 10_000_000m)
            throw new DomainException("مبلغ التحويل غير صحيح");
        var channel = (request.Channel ?? string.Empty).Trim().ToLowerInvariant();
        if (channel is not ("instapay" or "vodafone_cash"))
            throw new DomainException("قناة التحويل لازم تكون instapay أو vodafone_cash");
        var sender = (request.SenderName ?? string.Empty).Trim();
        if (sender.Length == 0 || sender.Length > 200)
            throw new DomainException("اسم المرسل مطلوب");

        // مطابقة مقترحة: قسط غير مدفوع بنفس المبلغ واسم قريب — اقتراح فقط، لا تسجيل دون موافقة.
        var today = EgyptTime.TodayLocal();
        var (fromUtc, _) = EgyptTime.LocalDateRangeToUtc(today.AddDays(-365), today);
        var (_, toUtc) = EgyptTime.LocalDateRangeToUtc(today.AddDays(365), today.AddDays(365));
        var candidates = await _repo.GetDueInstallmentsAsync(ownerUserId, fromUtc, toUtc, ct);
        var match = candidates
            .Where(c => c.Status != InstallmentStatus.Paid && c.Status != InstallmentStatus.Voided)
            .OrderBy(c => Math.Abs(c.Amount - request.Amount))
            .ThenBy(c => c.DueDate)
            .FirstOrDefault(c => c.Amount == request.Amount);
        var nameMatch = candidates.FirstOrDefault(c =>
            c.Status != InstallmentStatus.Paid &&
            c.CustomerName.Contains(sender, StringComparison.OrdinalIgnoreCase));
        var chosen = match ?? nameMatch;

        var approval = CompanyApproval.Create(ownerUserId, "transfer", request.Amount,
            chosen?.CustomerName ?? sender, chosen?.ContactId, chosen?.InstallmentId,
            channel, sender, request.Reference?.Trim(),
            chosen == null ? "لا مطابقة واضحة — راجع بنفسك" : $"مطابقة مقترحة: قسط {chosen.CustomerName} {chosen.Amount:0.##} جنيه ميعاده {chosen.DueDate:yyyy-MM-dd}");
        await _repo.AddApprovalAsync(approval, ct);
        await _repo.AddActivityAsync(CompanyActivity.Create(ownerUserId, "transfer_received",
            "تحويل محتاج تأكيدك",
            $"{sender} حوّل {request.Amount:0.##} جنيه عبر {(channel == "instapay" ? "InstaPay" : "Vodafone Cash")} — لم يُسجَّل شيء بعد.",
            chosen?.ContactId, chosen?.InstallmentId, request.Amount), ct);
        await _repo.AddNotificationAsync(Notification.CreateCompanyAlert(ownerUserId,
            "تحويل محتاج تأكيدك",
            $"{sender}: {request.Amount:0.##} جنيه. راجع ووافق عشان يتسجل.",
            chosen?.TransactionId, chosen?.InstallmentId), ct);
        await _repo.SaveChangesAsync(ct);
        await NotifyOwnerPushAsync(ownerUserId, "تحويل محتاج تأكيدك",
            $"{sender}: {request.Amount:0.##} جنيه — لم يُسجَّل بعد", ct);
        return ToDto(approval, approval.Note);
    }

    private async Task UpsertSuggestionStateAsync(Guid ownerUserId, string key, string status, CancellationToken ct)
    {
        var existing = await _repo.GetSuggestionStateAsync(ownerUserId, key, ct);
        if (existing == null)
            await _repo.AddSuggestionStateAsync(CompanySuggestionState.Create(ownerUserId, key, status), ct);
        else
            existing.SetStatus(status);
    }

    internal async Task NotifyOwnerPushAsync(Guid ownerUserId, string title, string body, CancellationToken ct)
    {
        if (_push == null) return;
        try
        {
            await _push.SendToUserAsync(ownerUserId,
                new PushMessage(title, body, new Dictionary<string, string> { ["type"] = "company" }), ct);
        }
        catch { /* الإشعار داخل التطبيق محفوظ أصلًا؛ فشل Push لا يلغي العملية */ }
    }

    internal static CompanyActivityDto ToDto(CompanyActivity a) => new()
    {
        Id = a.Id, Type = a.Type, Title = a.Title, Message = a.Message,
        ContactId = a.ContactId, Amount = a.Amount, CreatedAt = a.CreatedAt
    };

    internal static CompanyApprovalDto ToDto(CompanyApproval a, string? suggestedMatch) => new()
    {
        Id = a.Id, Type = a.Type, Status = a.Status, ContactId = a.ContactId,
        ContactName = a.ContactName, InstallmentId = a.InstallmentId, Amount = a.Amount,
        Channel = a.Channel, SenderName = a.SenderName, Reference = a.Reference,
        Note = a.Note, SuggestedMatch = suggestedMatch ?? a.Note,
        CreatedAt = a.CreatedAt, DecidedAt = a.DecidedAt
    };
}
