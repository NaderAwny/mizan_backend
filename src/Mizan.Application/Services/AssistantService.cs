using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Assistant;
using Mizan.Application.DTOs.Contacts;
using Mizan.Application.DTOs.Transactions;
using Mizan.Application.Helpers;
using Mizan.Application.Interfaces;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Exceptions;
using Mizan.Core.Interfaces;
using Mizan.Core.Time;

namespace Mizan.Application.Services;

public partial class AssistantService : IAssistantService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IAssistantSessionStore _sessionStore;
    private readonly IGeminiClient _geminiClient;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITransactionService _transactionService;
    private readonly IInstallmentDashboardService _installmentDashboardService;
    private readonly IReminderScanner _reminderScanner;
    private readonly AssistantOptions _options;
    private readonly ILogger<AssistantService> _logger;
    private readonly INotificationService? _notificationService;
    private readonly IContactService? _contactService;
    private readonly IVoiceNoteService? _voiceNoteService;

    public AssistantService(
        IAssistantSessionStore sessionStore,
        IGeminiClient geminiClient,
        IUnitOfWork unitOfWork,
        ITransactionService transactionService,
        IInstallmentDashboardService installmentDashboardService,
        IReminderScanner reminderScanner,
        IOptions<AssistantOptions> options,
        ILogger<AssistantService> logger,
        INotificationService? notificationService = null,
        IContactService? contactService = null,
        IVoiceNoteService? voiceNoteService = null)
    {
        _sessionStore = sessionStore;
        _geminiClient = geminiClient;
        _unitOfWork = unitOfWork;
        _transactionService = transactionService;
        _installmentDashboardService = installmentDashboardService;
        _reminderScanner = reminderScanner;
        _options = options.Value;
        _logger = logger;
        _notificationService = notificationService;
        _contactService = contactService;
        _voiceNoteService = voiceNoteService;
    }

    public async Task<SessionDto> StartSessionAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var session = await _sessionStore.CreateAsync(userId, _options.SessionIdleMinutes, cancellationToken);
        return new SessionDto
        {
            SessionId = session.Id,
            ExpiresAt = session.ExpiresAt
        };
    }

    public async Task<AssistantResponse> ProcessAsync(
        Guid userId,
        Guid? sessionId,
        string text,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new AssistantResponse
            {
                Type = "error",
                Message = "نص الأمر مطلوب."
            };
        }

        if (text.Length > _options.MaxTextLength)
        {
            return new AssistantResponse
            {
                Type = "error",
                Message = $"طول النص يتجاوز الحد المسموح به ({_options.MaxTextLength} حرف)."
            };
        }

        // 1. Session Loading / Creation & User Scoping
        AssistantSession session;
        bool sessionReset = false;

        if (sessionId.HasValue && sessionId.Value != Guid.Empty)
        {
            var existing = await _sessionStore.GetAsync(sessionId.Value, userId, cancellationToken);
            if (existing == null)
            {
                // Expired or not found for this user -> auto-create new session with sessionReset = true
                session = await _sessionStore.CreateAsync(userId, _options.SessionIdleMinutes, cancellationToken);
                sessionReset = true;
            }
            else if (existing.IsExpired())
            {
                // Expired -> renew session with sessionReset = true
                session = await _sessionStore.CreateAsync(userId, _options.SessionIdleMinutes, cancellationToken);
                sessionReset = true;
            }
            else
            {
                session = existing;
                session.Touch(_options.SessionIdleMinutes);
            }
        }
        else
        {
            session = await _sessionStore.CreateAsync(userId, _options.SessionIdleMinutes, cancellationToken);
        }

        var shopId = await ResolveShopIdAsync(userId, cancellationToken);
        var state = session.GetState();

        // Expire pending action if its 5-minute confirmation window passed
        if (state.PendingAction != null && !state.PendingAction.Executed && state.PendingAction.IsExpired(DateTime.UtcNow))
        {
            state.PendingAction = null;
        }

        // Clean up old executed pending actions after retention window (10 mins)
        if (state.PendingAction != null && state.PendingAction.Executed &&
            !state.PendingAction.IsExecutionResultRetained(DateTime.UtcNow, _options.PendingActionRetentionMinutes))
        {
            state.PendingAction = null;
        }

        // 2. Prepare Lightweight Context
        var egyptToday = EgyptTime.TodayLocal();
        (var contactsList, _) = await _unitOfWork.Contacts.GetPagedByOwnerAsync(userId, 1, 500, null, cancellationToken);
        var contactLookups = contactsList.Select(c => new ContactLookupDto { Id = c.Id, Name = c.Name, PhoneNumber = c.PhoneNumber }).ToList();

        var assistantContext = new AssistantContext
        {
            CurrentDateTime = DateTime.SpecifyKind(egyptToday, DateTimeKind.Utc),
            Contacts = contactLookups,
            PendingActionSummary = state.PendingAction != null
                ? $"ActionId={state.PendingAction.ActionId}, Intent={state.PendingAction.Intent}, Status={state.PendingAction.Status}"
                : null,
            AvailableOptions = state.PendingChoice?.Options.Select(o => $"{o.Index}: {o.Name}").ToList(),
            LastQuerySummary = state.LastQuery?.Intent.ToString()
        };

        var history = session.GetMessages();

        // 3. Plan with Gemini (tool-calling)
        var plan = await _geminiClient.PlanAsync(text, assistantContext, history, state, cancellationToken);

        var effectiveActions = plan.EffectiveActions();
        var isMultiTask = plan.OrderedItems.Count > 1 ||
                          effectiveActions.Count > 1 ||
                          (plan.Tools.Count > 0 && effectiveActions.Count > 0);

        if (isMultiTask)
        {
            // عقل المدير: كذا مهمة في طلب واحد = سلسلة بتشيك ليست،
            // وكل خطوة كتابة بتقف عند تأكيد صاحب المحل قبل اللي بعدها.
            var chainResponse = await StartChainAsync(
                state, plan, contactLookups, shopId, userId, cancellationToken);
            chainResponse.SessionReset = sessionReset;
            chainResponse.SessionId = session.Id;
            return await SaveSessionAndReturnAsync(session, state, text, chainResponse, cancellationToken);
        }

        if (plan.Tools.Count > 0)
        {
            var toolResponse = await ExecuteReadToolsAsync(
                plan.Tools, state, contactLookups, shopId, userId, cancellationToken);
            toolResponse.SessionReset = sessionReset;
            toolResponse.SessionId = session.Id;
            return await SaveSessionAndReturnAsync(session, state, text, toolResponse, cancellationToken);
        }

        if (plan.Action == null)
        {
            var sayResponse = new AssistantResponse
            {
                Type = "answer",
                Message = string.IsNullOrWhiteSpace(plan.Say) ? "ممكن توضّحلي أكتر؟" : plan.Say!.Trim(),
                SessionReset = sessionReset,
                SessionId = session.Id
            };
            return await SaveSessionAndReturnAsync(session, state, text, sayResponse, cancellationToken);
        }

        var parsed = plan.Action;

        // Fallback pattern matching for common Egyptian queries if Gemini returned Unknown or was not configured/failed
        if (parsed.Intent == AssistantIntent.Unknown)
        {
            var fallback = TryFallbackPatternMatching(text);
            if (fallback != null)
            {
                parsed = fallback;
            }
            else if (parsed.Notes == "KEY_NOT_CONFIGURED")
            {
                return SaveAndReturn(session, state, text, new AssistantResponse
                {
                    SessionId = session.Id,
                    SessionReset = sessionReset,
                    Type = "error",
                    Message = "خدمة المساعد الذكي غير مهيأة: يرجى إضافة متغير البيئة Gemini__ApiKey في لوحة تحكم السيرفر (MonsterASP)."
                });
            }
            else if (parsed.Notes != null && parsed.Notes.StartsWith("GEMINI_"))
            {
                return SaveAndReturn(session, state, text, new AssistantResponse
                {
                    SessionId = session.Id,
                    SessionReset = sessionReset,
                    Type = "error",
                    Message = "حصلت مشكلة مؤقتة أثناء الاتصال بخدمة الذكاء الاصطناعي (Gemini). يرجى التأكد من صلاحية المفتاح واسم الموديل والمحاولة مرة أخرى."
                });
            }
        }

        // 4. Validate Post-Gemini Output
        // If the model returned 0 for an omitted amount or on non-transactional intents, treat it as null
        if (parsed.Amount.HasValue && parsed.Amount.Value == 0)
        {
            parsed.Amount = null;
        }

        if (parsed.Amount.HasValue && (parsed.Amount.Value < 0 || parsed.Amount.Value > _options.MaxAmount))
        {
            return SaveAndReturn(session, state, text, new AssistantResponse
            {
                SessionId = session.Id,
                SessionReset = sessionReset,
                Type = "error",
                Message = $"المبلغ غير صحيح. يجب أن يكون أكبر من 0 ولا يتجاوز {_options.MaxAmount:N0} جنيه."
            });
        }

        // إجابة قصيرة على سؤال ناقص (رقم/بيع-شراء/كاش-آجل) بتتكمل حتمياً من النص
        EnrichParsedFromText(parsed, text, state);

        // طلب جديد صريح أثناء سلسلة واقفة = إلغاء السلسلة القديمة
        if (state.Chain != null &&
            parsed.FollowUpType == FollowUpType.None &&
            parsed.Intent != AssistantIntent.Unknown)
        {
            CancelChain(state);
        }

        // 5. Follow-Up Dispatching
        AssistantResponse response;

        switch (parsed.FollowUpType)
        {
            case FollowUpType.CancelPending:
                response = HandleCancelPending(session, state);
                break;

            case FollowUpType.SelectOption:
                response = await HandleSelectOptionAsync(session, state, parsed, contactLookups, shopId, userId, cancellationToken);
                break;

            case FollowUpType.FillMissing:
                response = HandleFillMissing(session, state, parsed, contactLookups, shopId, userId);
                break;

            case FollowUpType.ModifyPending:
                response = HandleModifyPending(session, state, parsed, contactLookups, shopId, userId);
                break;

            case FollowUpType.RepeatLastQuery:
                response = await HandleRepeatLastQueryAsync(session, state, parsed, contactLookups, shopId, userId, cancellationToken);
                break;

            case FollowUpType.ApplyToLastResults:
                response = HandleApplyToLastResults(session, state, parsed);
                break;

            default:
                response = await HandleDirectIntentAsync(session, state, parsed, contactLookups, shopId, userId, cancellationToken);
                break;
        }

        // خطوة سلسلة كانت واقفة على سؤال/اختيار واتحلّت بإجابة: علّمها وكمل اللي بعدها
        if (state.Chain != null &&
            response.Type is "answer" or "success" &&
            state.Chain.CurrentIndex < state.Chain.Steps.Count &&
            state.Chain.Steps[state.Chain.CurrentIndex].Status == "collecting")
        {
            var resolvedStep = state.Chain.Steps[state.Chain.CurrentIndex];
            resolvedStep.Status = "done";
            resolvedStep.ResultMessage = response.Message;
            state.Chain.CurrentIndex++;
            response = await AdvanceChainAsync(
                state, contactLookups, shopId, userId, cancellationToken, response.Message);
        }

        AttachChainSteps(state, response);
        response.SessionReset = sessionReset;
        response.SessionId = session.Id;

        return await SaveSessionAndReturnAsync(session, state, text, response, cancellationToken);
    }

    private AssistantResponse HandleCancelPending(AssistantSession session, SessionState state)
    {
        if (state.PendingAction != null && state.PendingAction.Status != PendingActionStatus.Executed)
        {
            state.PendingAction.Status = PendingActionStatus.Cancelled;
            state.PendingAction = null;
            var cancelledSteps = state.Chain != null ? ToStepDtos(state.Chain) : null;
            CancelChain(state);
            if (cancelledSteps != null)
            {
                foreach (var step in cancelledSteps.Where(x => x.Status is "pending" or "collecting" or "awaiting_confirmation"))
                    step.Status = "cancelled";
            }
            return new AssistantResponse
            {
                Type = "cancelled",
                Message = "تم إلغاء العملية المعلّقة بناءً على طلبك.",
                Steps = cancelledSteps
            };
        }

        return new AssistantResponse
        {
            Type = "answer",
            Message = "مفيش عملية معلّقة حالياً للإلغاء."
        };
    }

    private async Task<AssistantResponse> HandleSelectOptionAsync(
        AssistantSession session,
        SessionState state,
        ParsedCommand parsed,
        List<ContactLookupDto> contacts,
        Guid shopId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        if (state.PendingChoice == null || state.PendingChoice.Options.Count == 0)
        {
            return new AssistantResponse
            {
                Type = "clarification",
                Message = "مفيش خيارات معروضة حالياً للاختيار منها."
            };
        }

        var selectedIndex = parsed.SelectedOptionIndex;
        if (!selectedIndex.HasValue || selectedIndex.Value < 1 || selectedIndex.Value > state.PendingChoice.Options.Count)
        {
            return new AssistantResponse
            {
                Type = "clarification",
                Message = $"يرجى اختيار رقم صحيح من 1 إلى {state.PendingChoice.Options.Count}.",
                Options = state.PendingChoice.Options.Select(o => $"{o.Index}. {o.Name}").ToList()
            };
        }

        var chosenOption = state.PendingChoice.Options[selectedIndex.Value - 1];
        var intendedIntent = state.PendingChoice.Intent;
        state.PendingChoice = null; // Clear choice

        // لو فيه عملية بتتجمع، كمّلها بالعميل المختار من غير ما تضيع باقي بياناتها
        if (state.PendingAction != null &&
            state.PendingAction.Status == PendingActionStatus.Collecting &&
            state.PendingAction.Intent == intendedIntent)
        {
            var pending = state.PendingAction;
            pending.Payload.ContactId = chosenOption.Id;
            pending.Payload.ContactName = chosenOption.Name;
            pending.Payload.NeedsNewContact = false;
            var chosen = contacts.FirstOrDefault(c => c.Id == chosenOption.Id);
            if (pending.Intent == AssistantIntent.SendReminder && chosen != null)
                pending.Payload.PhoneNumber = chosen.PhoneNumber;
            return ContinuePendingAction(state, pending, contacts);
        }

        // Resume intended intent with the chosen contact
        var syntheticParsed = new ParsedCommand
        {
            Intent = intendedIntent,
            FollowUpType = FollowUpType.None,
            ContactName = chosenOption.Name,
            Amount = state.PendingAction?.Payload.Amount ?? parsed.Amount
        };

        return await HandleDirectIntentAsync(session, state, syntheticParsed, contacts, shopId, userId, cancellationToken);
    }

    private AssistantResponse HandleFillMissing(
        AssistantSession session,
        SessionState state,
        ParsedCommand parsed,
        List<ContactLookupDto> contacts,
        Guid shopId,
        Guid userId)
    {
        if (state.PendingAction == null || state.PendingAction.Status != PendingActionStatus.Collecting)
        {
            return new AssistantResponse
            {
                Type = "clarification",
                Message = "مش واضح تقصد ايه بالبيانات دي، تحب تسجّل بيع جديد أو تستعلم عن رصيد عميل؟"
            };
        }

        var pa = state.PendingAction;
        ApplyParsedToPending(pa, parsed, state, contacts);

        if (state.PendingChoice != null)
        {
            return new AssistantResponse
            {
                Type = "clarification",
                Message = state.PendingChoice.Prompt,
                Options = state.PendingChoice.Options.Select(o => $"{o.Index}. {o.Name}").ToList()
            };
        }

        return ContinuePendingAction(state, pa, contacts);
    }

    private AssistantResponse HandleModifyPending(
        AssistantSession session,
        SessionState state,
        ParsedCommand parsed,
        List<ContactLookupDto> contacts,
        Guid shopId,
        Guid userId)
    {
        if (state.PendingAction == null || state.PendingAction.Status == PendingActionStatus.Executed)
        {
            return new AssistantResponse
            {
                Type = "clarification",
                Message = "مفيش عملية معلّقة حالياً لتعديلها."
            };
        }

        var pa = state.PendingAction;
        ApplyParsedToPending(pa, parsed, state, contacts);

        if (state.PendingChoice != null)
        {
            return new AssistantResponse
            {
                Type = "clarification",
                Message = state.PendingChoice.Prompt,
                Options = state.PendingChoice.Options.Select(o => $"{o.Index}. {o.Name}").ToList()
            };
        }

        return ContinuePendingAction(state, pa, contacts);
    }

    /// <summary>دمج بيانات المتابعة/التعديل في الـ PendingAction (بما فيها حقول التقسيط والرقم).</summary>
    private void ApplyParsedToPending(
        PendingAction pa,
        ParsedCommand parsed,
        SessionState state,
        List<ContactLookupDto> contacts)
    {
        if (parsed.Amount.HasValue && parsed.Amount.Value > 0)
            pa.Payload.Amount = parsed.Amount.Value;

        if (!string.IsNullOrWhiteSpace(parsed.ContactName) &&
            !string.Equals(parsed.ContactName.Trim(), pa.Payload.ContactName, StringComparison.Ordinal))
        {
            var match = ArabicTextNormalizer.MatchContact(parsed.ContactName, contacts);
            if (match.IsAmbiguous)
            {
                state.PendingChoice = new PendingChoice
                {
                    Prompt = "لقيت أكتر من عميل بالاسم ده، تقصد مين فيهم؟",
                    Intent = pa.Intent,
                    Options = match.AmbiguousMatches.Select((c, i) => new ChoiceOption { Index = i + 1, Id = c.Id, Name = c.Name }).ToList()
                };
            }
            else if (match.HasMatch)
            {
                pa.Payload.ContactId = match.MatchedContact!.Id;
                pa.Payload.ContactName = match.MatchedContact.Name;
                pa.Payload.NeedsNewContact = false;
                if (pa.Intent == AssistantIntent.SendReminder)
                    pa.Payload.PhoneNumber = match.MatchedContact.PhoneNumber;
            }
            else
            {
                pa.Payload.ContactId = null;
                pa.Payload.ContactName = parsed.ContactName.Trim();
                pa.Payload.NeedsNewContact = pa.Intent is
                    AssistantIntent.CreateTransaction or
                    AssistantIntent.RecordPayment or
                    AssistantIntent.MarkInstallmentPaid or
                    AssistantIntent.SendReminder;
            }
        }

        if (!string.IsNullOrWhiteSpace(parsed.PhoneNumber))
            pa.Payload.PhoneNumber = parsed.PhoneNumber.Trim();

        if (parsed.TransactionType.HasValue)
            pa.TransactionType = parsed.TransactionType.Value;

        if (parsed.PaymentMethod.HasValue)
        {
            pa.PaymentMethod = parsed.PaymentMethod.Value;
            if (parsed.IsInstallment != true)
                pa.Payload.IsInstallment = false;
        }

        if (parsed.IsInstallment.HasValue)
        {
            pa.Payload.IsInstallment = parsed.IsInstallment.Value;
            if (parsed.IsInstallment.Value)
            {
                pa.PaymentMethod = PaymentMethod.Deferred;
                pa.Payload.InstallmentPlanMode ??= InstallmentPlanMode.Automatic;
                pa.Payload.InstallmentFrequency ??= InstallmentFrequency.Monthly;
            }
        }

        if (parsed.InstallmentsCount.HasValue)
            pa.Payload.InstallmentsCount = parsed.InstallmentsCount.Value;

        if (parsed.FirstInstallmentDate.HasValue)
            pa.Payload.FirstInstallmentDate = parsed.FirstInstallmentDate.Value;

        if (parsed.InstallmentFrequency.HasValue)
            pa.Payload.InstallmentFrequency = parsed.InstallmentFrequency.Value;

        if (parsed.InstallmentPlanMode.HasValue)
            pa.Payload.InstallmentPlanMode = parsed.InstallmentPlanMode.Value;

        if (parsed.CustomInstallments is { Count: > 0 })
            pa.Payload.CustomInstallments = parsed.CustomInstallments;

        if (parsed.DueDate.HasValue)
        {
            pa.Payload.DueDate = parsed.DueDate.Value;
            if (pa.Payload.IsInstallment == true && !pa.Payload.FirstInstallmentDate.HasValue)
                pa.Payload.FirstInstallmentDate = parsed.DueDate.Value;
        }

        if (parsed.IsVip.HasValue)
            pa.Payload.IsVip = parsed.IsVip.Value;

        if (!string.IsNullOrWhiteSpace(parsed.NewName))
            pa.Payload.NewName = parsed.NewName.Trim();

        if (!string.IsNullOrWhiteSpace(parsed.Notes))
            pa.Payload.Notes = parsed.Notes.Trim();
    }

    private async Task<AssistantResponse> HandleRepeatLastQueryAsync(
        AssistantSession session,
        SessionState state,
        ParsedCommand parsed,
        List<ContactLookupDto> contacts,
        Guid shopId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        if (state.LastQuery == null)
        {
            return new AssistantResponse
            {
                Type = "clarification",
                Message = "مفيش استعلام سابق لتكراره."
            };
        }

        var repeatedIntent = state.LastQuery.Intent;
        var newContactName = !string.IsNullOrWhiteSpace(parsed.ContactName)
            ? parsed.ContactName
            : state.LastQuery.ContactName;

        var syntheticParsed = new ParsedCommand
        {
            Intent = repeatedIntent,
            FollowUpType = FollowUpType.None,
            ContactName = newContactName,
            DueDate = parsed.DueDate ?? state.LastQuery.DateFrom
        };

        return await HandleDirectIntentAsync(session, state, syntheticParsed, contacts, shopId, userId, cancellationToken);
    }

    private AssistantResponse HandleApplyToLastResults(AssistantSession session, SessionState state, ParsedCommand parsed)
    {
        if (state.LastResultRefs == null || state.LastResultRefs.Items.Count == 0)
        {
            return new AssistantResponse
            {
                Type = "clarification",
                Message = "مفيش قائمة معروضة حالياً لتطبيق الإجراء عليها."
            };
        }

        var items = state.LastResultRefs.Items;
        var contactNames = items.Select(i => i.ContactName).Distinct().ToList();
        var contactIds = items.Where(i => i.ContactId.HasValue).Select(i => i.ContactId!.Value).Distinct().ToList();

        var pa = new PendingAction
        {
            ActionId = Guid.NewGuid(),
            Intent = AssistantIntent.SendReminder,
            Status = PendingActionStatus.AwaitingConfirmation,
            ExpiresAt = DateTime.UtcNow.AddMinutes(_options.PendingActionMinutes),
            Payload = new PendingActionPayload
            {
                TargetContactIds = contactIds,
                TargetContactNames = contactNames
            }
        };

        state.PendingAction = pa;
        return BuildConfirmationCard(pa);
    }

    private async Task<AssistantResponse> HandleDirectIntentAsync(
        AssistantSession session,
        SessionState state,
        ParsedCommand parsed,
        List<ContactLookupDto> contacts,
        Guid shopId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        switch (parsed.Intent)
        {
            case AssistantIntent.SalesToday:
                return await HandleSalesTodayAsync(state, shopId, cancellationToken);

            case AssistantIntent.SalesRange:
                return await HandleSalesRangeAsync(state, parsed, shopId, cancellationToken);

            case AssistantIntent.TotalDebts:
                return await HandleTotalDebtsAsync(state, shopId, cancellationToken);

            case AssistantIntent.ListOverdueInstallments:
                return await HandleListOverdueInstallmentsAsync(state, shopId, cancellationToken);

            case AssistantIntent.ListDueToday:
                return await HandleListDueTodayAsync(state, shopId, cancellationToken);

            case AssistantIntent.ContactBalance:
                return await HandleContactBalanceAsync(state, parsed, contacts, shopId, userId, cancellationToken);

            case AssistantIntent.CreateTransaction:
                return HandleCreateTransaction(state, parsed, contacts);

            case AssistantIntent.RecordPayment:
            case AssistantIntent.MarkInstallmentPaid:
                return await HandleRecordPaymentAsync(state, parsed, contacts, shopId, userId, cancellationToken);

            case AssistantIntent.SendReminder:
                return HandleSingleReminder(state, parsed, contacts);

            case AssistantIntent.CreateContact:
                return HandleCreateContact(state, parsed, contacts);

            case AssistantIntent.SetContactVip:
                return HandleSetContactVip(state, parsed, contacts);

            case AssistantIntent.UpdateContactPhone:
                return HandleUpdateContactPhone(state, parsed, contacts);

            case AssistantIntent.UpdateContactName:
                return HandleUpdateContactName(state, parsed, contacts);

            case AssistantIntent.DeleteTransaction:
                return await HandleDeleteTransactionAsync(state, parsed, contacts, userId, cancellationToken);

            case AssistantIntent.Unknown:
            default:
                return new AssistantResponse
                {
                    Type = "answer",
                    Message = "أهلاً بك في ميزان! تقدر تسألني بالعامية المصرية زي:\n• «قولي مبيعات النهارده كام؟»\n• «أحمد عليه كام؟»\n• «مين عنده قسط متأخر؟»\n• «سجّل إن محمد أخد بضاعة بـ 2000 جنيه آجل»\n• «أحمد دفع 500»"
                };
        }
    }

    private async Task<AssistantResponse> HandleSalesTodayAsync(SessionState state, Guid shopId, CancellationToken ct)
    {
        var egyptToday = EgyptTime.TodayLocal();
        var stats = await _transactionService.GetDailyStatisticsAsync(shopId, egyptToday.Date, ct);

        state.LastQuery = new LastQueryInfo
        {
            Intent = AssistantIntent.SalesToday,
            DateFrom = egyptToday.Date
        };

        var formattedSales = stats.TotalSales.ToString("N0");
        return new AssistantResponse
        {
            Type = "answer",
            Message = $"مبيعات النهارده {formattedSales} جنيه من إجمالي {stats.OperationsCount} عملية.",
            Data = new
            {
                totalSales = stats.TotalSales,
                operationsCount = stats.OperationsCount,
                date = egyptToday.ToString("yyyy-MM-dd")
            }
        };
    }

    private async Task<AssistantResponse> HandleSalesRangeAsync(SessionState state, ParsedCommand parsed, Guid shopId, CancellationToken ct)
    {
        var targetDate = parsed.DueDate ?? EgyptTime.TodayLocal();
        var stats = await _transactionService.GetDailyStatisticsAsync(shopId, targetDate.Date, ct);

        state.LastQuery = new LastQueryInfo
        {
            Intent = AssistantIntent.SalesRange,
            DateFrom = targetDate.Date
        };

        var formattedSales = stats.TotalSales.ToString("N0");
        return new AssistantResponse
        {
            Type = "answer",
            Message = $"مبيعات يوم {targetDate:yyyy-MM-dd} بلغت {formattedSales} جنيه من {stats.OperationsCount} عملية.",
            Data = new
            {
                totalSales = stats.TotalSales,
                operationsCount = stats.OperationsCount,
                date = targetDate.ToString("yyyy-MM-dd")
            }
        };
    }

    private async Task<AssistantResponse> HandleTotalDebtsAsync(SessionState state, Guid shopId, CancellationToken ct)
    {
        var dashboard = await _installmentDashboardService.GetDashboardAsync(shopId, ct);

        state.LastQuery = new LastQueryInfo { Intent = AssistantIntent.TotalDebts };

        var remainingDebt = dashboard.TotalOverdueAmount + dashboard.TotalDueTodayAmount + dashboard.TotalUpcomingAmount;
        var totalDebt = remainingDebt + dashboard.TotalPaidAmount;

        var remainingFormatted = remainingDebt.ToString("N0");
        var debtFormatted = totalDebt.ToString("N0");

        return new AssistantResponse
        {
            Type = "answer",
            Message = $"إجمالي الديون المستحقة في السوق {remainingFormatted} جنيه (من أصل {debtFormatted} جنيه) عبر {dashboard.TotalDebtsCount} خطة تقسيط.",
            Data = new
            {
                totalDebt = totalDebt,
                totalPaid = dashboard.TotalPaidAmount,
                totalRemaining = remainingDebt,
                plansCount = dashboard.TotalDebtsCount
            }
        };
    }

    private async Task<AssistantResponse> HandleListOverdueInstallmentsAsync(SessionState state, Guid shopId, CancellationToken ct)
    {
        var history = await _installmentDashboardService.GetHistoryAsync(shopId, "overdue", 1, 20, ct);

        if (history.Items.Count == 0)
        {
            return new AssistantResponse
            {
                Type = "answer",
                Message = "الحمد لله، مفيش أي أقساط متأخرة حالياً."
            };
        }

        state.LastResultRefs = new LastResultRefs
        {
            Category = "overdue_installments",
            Items = history.Items.Select(i => new ResultRefItem
            {
                Id = i.InstallmentId,
                ContactId = i.ContactId,
                ContactName = i.ContactName,
                Amount = i.Amount,
                DueDate = i.DueDate
            }).ToList()
        };

        state.LastQuery = new LastQueryInfo { Intent = AssistantIntent.ListOverdueInstallments };

        var lines = history.Items.Take(5).Select(i =>
            $"• {i.ContactName}: {i.Amount:N0} جنيه (متأخر {i.DaysOverdue} يوم)");

        var msg = $"يوجد {history.TotalCount} قسط متأخر:\n" + string.Join("\n", lines) +
                  (history.TotalCount > 5 ? $"\n... و {history.TotalCount - 5} أقساط أخرى." : "");

        return new AssistantResponse
        {
            Type = "answer",
            Message = msg,
            Data = new
            {
                totalCount = history.TotalCount,
                items = state.LastResultRefs.Items
            }
        };
    }

    private async Task<AssistantResponse> HandleListDueTodayAsync(SessionState state, Guid shopId, CancellationToken ct)
    {
        var history = await _installmentDashboardService.GetHistoryAsync(shopId, "dueToday", 1, 20, ct);

        if (history.Items.Count == 0)
        {
            return new AssistantResponse
            {
                Type = "answer",
                Message = "مفيش أقساط مستحقة النهارده."
            };
        }

        state.LastResultRefs = new LastResultRefs
        {
            Category = "due_today_installments",
            Items = history.Items.Select(i => new ResultRefItem
            {
                Id = i.InstallmentId,
                ContactId = i.ContactId,
                ContactName = i.ContactName,
                Amount = i.Amount,
                DueDate = i.DueDate
            }).ToList()
        };

        state.LastQuery = new LastQueryInfo { Intent = AssistantIntent.ListDueToday };

        var lines = history.Items.Select(i =>
            $"• {i.ContactName}: {i.Amount:N0} جنيه (مستحق اليوم)");

        var msg = $"الأقساط المستحقة النهارده ({history.TotalCount}):\n" + string.Join("\n", lines);

        return new AssistantResponse
        {
            Type = "answer",
            Message = msg,
            Data = new
            {
                totalCount = history.TotalCount,
                items = state.LastResultRefs.Items
            }
        };
    }

    private async Task<AssistantResponse> HandleContactBalanceAsync(
        SessionState state,
        ParsedCommand parsed,
        List<ContactLookupDto> contacts,
        Guid shopId,
        Guid userId,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(parsed.ContactName))
        {
            return new AssistantResponse
            {
                Type = "question",
                Message = "عايز تعرف حساب مين من العملاء؟"
            };
        }

        var match = ArabicTextNormalizer.MatchContact(parsed.ContactName, contacts);

        if (match.IsAmbiguous)
        {
            state.PendingChoice = new PendingChoice
            {
                Prompt = "لقيت أكتر من عميل، تقصد مين فيهم؟",
                Intent = AssistantIntent.ContactBalance,
                Options = match.AmbiguousMatches.Select((c, i) => new ChoiceOption { Index = i + 1, Id = c.Id, Name = c.Name }).ToList()
            };

            return new AssistantResponse
            {
                Type = "clarification",
                Message = state.PendingChoice.Prompt,
                Options = state.PendingChoice.Options.Select(o => $"{o.Index}. {o.Name}").ToList()
            };
        }

        if (!match.HasMatch)
        {
            return new AssistantResponse
            {
                Type = "clarification",
                Message = $"لم أتمكن من العثور على عميل باسم «{parsed.ContactName}»."
            };
        }

        var contact = match.MatchedContact!;
        var contactDetails = await _unitOfWork.Contacts.GetByIdWithTransactionsAsync(contact.Id, userId, ct);

        if (contactDetails == null)
        {
            return new AssistantResponse
            {
                Type = "answer",
                Message = $"العميل {contact.Name} ليس لديه أي معاملات مسجلة."
            };
        }

        var activeTxs = contactDetails.Transactions?.Where(t => t.IsActive).ToList() ?? new List<Transaction>();

        // Calculate debts and balance
        // Total credit/deferred sales
        var deferredSales = activeTxs
            .Where(t => t.Type == TransactionType.Sale && t.PaymentMethod == PaymentMethod.Deferred)
            .Sum(t => t.Amount);

        // Payments and collections
        var collections = activeTxs
            .Where(t => t.Type == TransactionType.InstallmentCollection)
            .Sum(t => t.Amount);

        // Installment remaining
        var allInstallments = activeTxs.SelectMany(t => t.Installments).ToList();
        decimal unpaidInstallments = 0m;
        if (allInstallments.Count > 0)
        {
            unpaidInstallments = allInstallments
                .Where(i => i.Status != InstallmentStatus.Paid && i.Status != InstallmentStatus.Voided)
                .Sum(i => i.Amount);
        }

        var remainingBalance = unpaidInstallments > 0 ? unpaidInstallments : Math.Max(0m, deferredSales - collections);

        state.LastQuery = new LastQueryInfo
        {
            Intent = AssistantIntent.ContactBalance,
            ContactId = contact.Id,
            ContactName = contact.Name
        };

        return new AssistantResponse
        {
            Type = "answer",
            Message = remainingBalance > 0
                ? $"العميل {contact.Name} عليه حالياً {remainingBalance:N0} جنيه."
                : $"العميل {contact.Name} حسابه خالص ومفيش عليه ديون حالياً.",
            Data = new
            {
                contactId = contact.Id,
                contactName = contact.Name,
                remainingDebt = remainingBalance,
                totalOperations = activeTxs.Count
            }
        };
    }

    private AssistantResponse HandleCreateTransaction(
        SessionState state,
        ParsedCommand parsed,
        List<ContactLookupDto> contacts)
    {
        var pa = new PendingAction
        {
            ActionId = Guid.NewGuid(),
            Intent = AssistantIntent.CreateTransaction,
            // مفيش افتراض: نوع العملية وطريقة الدفع لو ناقصين هنسأل عنهم
            TransactionType = parsed.TransactionType,
            PaymentMethod = parsed.IsInstallment == true
                ? PaymentMethod.Deferred
                : parsed.PaymentMethod,
            Status = PendingActionStatus.Collecting,
            ExpiresAt = DateTime.UtcNow.AddMinutes(_options.PendingActionMinutes),
            Payload = new PendingActionPayload
            {
                Amount = parsed.Amount,
                Notes = parsed.Notes,
                DueDate = parsed.DueDate,
                PhoneNumber = parsed.PhoneNumber,
                IsInstallment = parsed.IsInstallment,
                InstallmentPlanMode = parsed.IsInstallment == true
                    ? parsed.InstallmentPlanMode ?? InstallmentPlanMode.Automatic
                    : parsed.InstallmentPlanMode,
                InstallmentsCount = parsed.InstallmentsCount,
                FirstInstallmentDate = parsed.FirstInstallmentDate,
                InstallmentFrequency = parsed.IsInstallment == true
                    ? parsed.InstallmentFrequency ?? InstallmentFrequency.Monthly
                    : parsed.InstallmentFrequency,
                CustomInstallments = parsed.CustomInstallments
            }
        };

        if (!string.IsNullOrWhiteSpace(parsed.ContactName))
        {
            var match = ArabicTextNormalizer.MatchContact(parsed.ContactName, contacts);
            if (match.IsAmbiguous)
            {
                state.PendingAction = pa;
                state.PendingChoice = new PendingChoice
                {
                    Prompt = "لقيت أكتر من عميل بالاسم ده، تقصد مين فيهم؟",
                    Intent = AssistantIntent.CreateTransaction,
                    Options = match.AmbiguousMatches.Select((c, i) => new ChoiceOption { Index = i + 1, Id = c.Id, Name = c.Name }).ToList()
                };

                return new AssistantResponse
                {
                    Type = "clarification",
                    Message = state.PendingChoice.Prompt,
                    Options = state.PendingChoice.Options.Select(o => $"{o.Index}. {o.Name}").ToList()
                };
            }

            if (match.HasMatch)
            {
                pa.Payload.ContactId = match.MatchedContact!.Id;
                pa.Payload.ContactName = match.MatchedContact.Name;
            }
            else
            {
                // عميل مش موجود: هنقترح إضافته ونسأل عن رقمه قبل أي تسجيل
                pa.Payload.ContactName = parsed.ContactName.Trim();
                pa.Payload.NeedsNewContact = true;
            }
        }

        return ContinuePendingAction(state, pa, contacts);
    }

    private async Task<AssistantResponse> HandleRecordPaymentAsync(
        SessionState state,
        ParsedCommand parsed,
        List<ContactLookupDto> contacts,
        Guid shopId,
        Guid userId,
        CancellationToken ct)
    {
        var pa = new PendingAction
        {
            ActionId = Guid.NewGuid(),
            Intent = AssistantIntent.RecordPayment,
            TransactionType = TransactionType.InstallmentCollection,
            PaymentMethod = PaymentMethod.Cash,
            Status = PendingActionStatus.Collecting,
            ExpiresAt = DateTime.UtcNow.AddMinutes(_options.PendingActionMinutes),
            Payload = new PendingActionPayload
            {
                Amount = parsed.Amount,
                Notes = parsed.Notes,
                PhoneNumber = parsed.PhoneNumber
            }
        };

        if (!string.IsNullOrWhiteSpace(parsed.ContactName))
        {
            var match = ArabicTextNormalizer.MatchContact(parsed.ContactName, contacts);
            if (match.IsAmbiguous)
            {
                state.PendingAction = pa;
                state.PendingChoice = new PendingChoice
                {
                    Prompt = "لقيت أكتر من عميل بالاسم ده، تقصد مين فيهم؟",
                    Intent = AssistantIntent.RecordPayment,
                    Options = match.AmbiguousMatches.Select((c, i) => new ChoiceOption { Index = i + 1, Id = c.Id, Name = c.Name }).ToList()
                };

                return new AssistantResponse
                {
                    Type = "clarification",
                    Message = state.PendingChoice.Prompt,
                    Options = state.PendingChoice.Options.Select(o => $"{o.Index}. {o.Name}").ToList()
                };
            }

            if (match.HasMatch)
            {
                pa.Payload.ContactId = match.MatchedContact!.Id;
                pa.Payload.ContactName = match.MatchedContact.Name;
            }
            else
            {
                pa.Payload.ContactName = parsed.ContactName.Trim();
                pa.Payload.NeedsNewContact = true;
            }
        }

        // Rule #4: Pick oldest unpaid installment for this contact and show its number and due date!
        if (pa.Payload.ContactId.HasValue)
        {
            var contactDetails = await _unitOfWork.Contacts.GetByIdWithTransactionsAsync(pa.Payload.ContactId.Value, userId, ct);
            if (contactDetails != null)
            {
                var oldestUnpaid = contactDetails.Transactions?
                    .Where(t => t.IsActive)
                    .SelectMany(t => t.Installments)
                    .Where(i => i.Status != InstallmentStatus.Paid && i.Status != InstallmentStatus.Voided)
                    .OrderBy(i => i.DueDate)
                    .FirstOrDefault();

                if (oldestUnpaid != null)
                {
                    pa.Payload.InstallmentId = oldestUnpaid.Id;
                    pa.Payload.InstallmentNumber = oldestUnpaid.InstallmentNumber;
                    pa.Payload.DueDate = oldestUnpaid.DueDate;
                }
            }
        }

        return ContinuePendingAction(state, pa, contacts);
    }

    private AssistantResponse HandleSingleReminder(
        SessionState state,
        ParsedCommand parsed,
        List<ContactLookupDto> contacts)
    {
        if (string.IsNullOrWhiteSpace(parsed.ContactName))
        {
            return new AssistantResponse
            {
                Type = "question",
                Message = "مين العميل اللي تحب تفكره بالقسط؟"
            };
        }

        var pa = new PendingAction
        {
            ActionId = Guid.NewGuid(),
            Intent = AssistantIntent.SendReminder,
            Status = PendingActionStatus.Collecting,
            ExpiresAt = DateTime.UtcNow.AddMinutes(_options.PendingActionMinutes),
            Payload = new PendingActionPayload
            {
                ContactName = parsed.ContactName.Trim(),
                PhoneNumber = parsed.PhoneNumber
            }
        };

        var match = ArabicTextNormalizer.MatchContact(parsed.ContactName, contacts);
        if (match.IsAmbiguous)
        {
            state.PendingAction = pa;
            state.PendingChoice = new PendingChoice
            {
                Prompt = "لقيت أكتر من عميل بالاسم ده، تقصد مين فيهم؟",
                Intent = AssistantIntent.SendReminder,
                Options = match.AmbiguousMatches.Select((c, i) => new ChoiceOption { Index = i + 1, Id = c.Id, Name = c.Name }).ToList()
            };

            return new AssistantResponse
            {
                Type = "clarification",
                Message = state.PendingChoice.Prompt,
                Options = state.PendingChoice.Options.Select(o => $"{o.Index}. {o.Name}").ToList()
            };
        }

        if (match.HasMatch)
        {
            pa.Payload.ContactId = match.MatchedContact!.Id;
            pa.Payload.ContactName = match.MatchedContact.Name;
            // رقم العميل المسجل هو الأساس؛ لو ناقص/غلط هنسأل عنه ومش هنكمل متابعة
            pa.Payload.PhoneNumber ??= match.MatchedContact.PhoneNumber;
        }
        else
        {
            // عميل مش موجود: اقتراح إضافة + سؤال عن الرقم، ومفيش متابعة من غير رقم صحيح
            pa.Payload.NeedsNewContact = true;
        }

        return ContinuePendingAction(state, pa, contacts);
    }

    private AssistantResponse BuildConfirmationCard(PendingAction pa)
    {
        pa.Status = PendingActionStatus.AwaitingConfirmation;
        pa.ExpiresAt = DateTime.UtcNow.AddMinutes(_options.PendingActionMinutes);

        string summary;
        string promptMessage;

        var amountFormatted = (pa.Payload.Amount ?? 0).ToString("N0");
        var contact = pa.Payload.ContactName ?? "طرف غير محدد";

        if (pa.Intent == AssistantIntent.CreateTransaction)
        {
            var isPurchase = pa.TransactionType == TransactionType.Purchase;
            var isInstallment = pa.Payload.IsInstallment == true;
            var typeText = isInstallment
                ? $"تقسيط على {pa.Payload.InstallmentsCount ?? pa.Payload.CustomInstallments?.Count ?? 0} أقساط" +
                  (pa.Payload.FirstInstallmentDate.HasValue
                      ? $"، أول قسط {pa.Payload.FirstInstallmentDate:yyyy-MM-dd}"
                      : "")
                : pa.PaymentMethod == PaymentMethod.Deferred ? "آجل" : "نقدي";
            var newContactText = pa.Payload.NeedsNewContact
                ? $"إضافة عميل جديد «{contact}» برقم {pa.Payload.PhoneNumber} وبعدين "
                : "";
            summary = $"{newContactText}تسجيل {(isPurchase ? "شراء" : "بيع")} ({typeText}) {(isPurchase ? "من" : "للعميل")} {contact} بمبلغ {amountFormatted} جنيه.";
            promptMessage = $"{newContactText}سجّل {(isPurchase ? "شراء" : "بيع")} {contact} بـ {amountFormatted} جنيه ({typeText})؟ اضغط تأكيد للتنفيذ.";
        }
        else if (pa.Intent == AssistantIntent.SendReminder)
        {
            var count = pa.Payload.TargetContactIds?.Count ?? 0;
            if (count > 0)
            {
                var names = pa.Payload.TargetContactNames ?? new List<string>();
                var preview = string.Join("، ", names.Take(3)) + (names.Count > 3 ? $" و {names.Count - 3} آخرين" : "");
                summary = $"إرسال تذكيرات بمواعيد الأقساط لـ {count} عميل ({preview})";
                promptMessage = $"جاهز لإرسال تذكيرات لـ {count} عميل ({preview}). هل تريد التأكيد؟";
            }
            else
            {
                var newContactText = pa.Payload.NeedsNewContact
                    ? $"إضافة عميل جديد «{contact}» برقم {pa.Payload.PhoneNumber} وبعدين "
                    : "";
                summary = $"{newContactText}إرسال تذكير للعميل {contact} ({pa.Payload.PhoneNumber}) بموعد القسط المستحق.";
                promptMessage = $"{newContactText}جاهز لإرسال تذكير للعميل {contact} على {pa.Payload.PhoneNumber}. هل تريد التأكيد؟";
            }
        }
        else if (pa.Intent == AssistantIntent.RecordPayment || pa.Intent == AssistantIntent.MarkInstallmentPaid)
        {
            if (pa.Payload.InstallmentNumber.HasValue && pa.Payload.DueDate.HasValue)
            {
                summary = $"سداد القسط رقم {pa.Payload.InstallmentNumber} للعميل {contact} المستحق بتاريخ {pa.Payload.DueDate:yyyy-MM-dd} بمبلغ {amountFormatted} جنيه.";
                promptMessage = $"سداد القسط رقم {pa.Payload.InstallmentNumber} للعميل {contact} بمبلغ {amountFormatted} جنيه؟ اضغط تأكيد للتنفيذ.";
            }
            else
            {
                summary = $"سداد دفعة نقدية من حساب العميل {contact} بمبلغ {amountFormatted} جنيه.";
                promptMessage = $"سداد {amountFormatted} جنيه من حساب {contact}؟ اضغط تأكيد للتنفيذ.";
            }
        }
        else if (pa.Intent == AssistantIntent.CreateContact)
        {
            var vipText = (pa.Payload.IsVip ?? false) ? " (مميز/VIP)" : "";
            var phoneText = !string.IsNullOrWhiteSpace(pa.Payload.PhoneNumber) ? $"، رقمه {pa.Payload.PhoneNumber}" : "";
            summary = $"إضافة عميل جديد: {pa.Payload.ContactName}{vipText}{phoneText}.";
            promptMessage = $"ضيف عميل جديد اسمه «{pa.Payload.ContactName}»{vipText}{phoneText}؟ اضغط تأكيد.";
        }
        else if (pa.Intent == AssistantIntent.SetContactVip)
        {
            var direction = (pa.Payload.IsVip ?? true) ? "تحويل لمميز (VIP)" : "إلغاء التمييز";
            summary = $"{direction} للعميل {pa.Payload.ContactName}.";
            promptMessage = $"{direction} للعميل «{pa.Payload.ContactName}»؟ اضغط تأكيد.";
        }
        else if (pa.Intent == AssistantIntent.UpdateContactPhone)
        {
            summary = $"تحديث رقم هاتف «{pa.Payload.ContactName}» إلى {pa.Payload.PhoneNumber}.";
            promptMessage = $"تعديل رقم «{pa.Payload.ContactName}» إلى {pa.Payload.PhoneNumber}؟ اضغط تأكيد.";
        }
        else if (pa.Intent == AssistantIntent.UpdateContactName)
        {
            summary = $"تغيير اسم «{pa.Payload.ContactName}» إلى «{pa.Payload.NewName}».";
            promptMessage = $"تغيير اسم «{pa.Payload.ContactName}» إلى «{pa.Payload.NewName}»؟ اضغط تأكيد.";
        }
        else if (pa.Intent == AssistantIntent.DeleteTransaction)
        {
            summary = $"حذف عملية للعميل {pa.Payload.ContactName ?? "غير محدد"} بمبلغ {amountFormatted} جنيه. سيتم إلغاء الأقساط غير المدفوعة.";
            promptMessage = $"⚠️ حذف عملية «{pa.Payload.ContactName ?? "غير محدد"}» بمبلغ {amountFormatted} جنيه؟ هذا سيلغي كل الأقساط غير المدفوعة. اضغط تأكيد.";
        }
        else
        {
            summary = $"تنفيذ العملية للعميل {contact} بمبلغ {amountFormatted} جنيه.";
            promptMessage = $"تأكيد تنفيذ العملية للعميل {contact} بمبلغ {amountFormatted} جنيه؟";
        }

        return new AssistantResponse
        {
            Type = "confirmation",
            Message = promptMessage,
            PendingAction = new PendingActionDto
            {
                ActionId = pa.ActionId,
                Intent = pa.Intent.ToString(),
                Summary = summary,
                ContactName = pa.Payload.ContactName,
                Amount = pa.Payload.Amount,
                InstallmentNumber = pa.Payload.InstallmentNumber,
                DueDate = pa.Payload.DueDate,
                ExpiresAt = pa.ExpiresAt,
                PhoneNumber = pa.Payload.PhoneNumber,
                IsVip = pa.Payload.IsVip,
                PaymentMethod = pa.Payload.IsInstallment == true
                    ? "Installments"
                    : pa.PaymentMethod?.ToString(),
                IsInstallment = pa.Payload.IsInstallment,
                InstallmentsCount = pa.Payload.InstallmentsCount,
                TransactionId = pa.Payload.TransactionId
            }
        };
    }

    public async Task<AssistantResponse> ConfirmAsync(
        Guid userId,
        Guid sessionId,
        Guid actionId,
        CancellationToken cancellationToken = default)
    {
        var session = await _sessionStore.GetAsync(sessionId, userId, cancellationToken);
        if (session == null)
            throw new NotFoundException("الجلسة غير موجودة");

        var state = session.GetState();

        if (state.PendingAction == null || state.PendingAction.ActionId != actionId)
        {
            return new AssistantResponse
            {
                SessionId = session.Id,
                Type = "error",
                Message = "العملية المعلّقة غير موجودة أو تم إلغاؤها."
            };
        }

        var pa = state.PendingAction;

        // Idempotency: If already executed, return cached result if still within 10-minute retention window
        if (pa.Executed)
        {
            if (pa.IsExecutionResultRetained(DateTime.UtcNow, _options.PendingActionRetentionMinutes) &&
                !string.IsNullOrWhiteSpace(pa.ExecutionResultJson))
            {
                try
                {
                    var cached = JsonSerializer.Deserialize<AssistantResponse>(pa.ExecutionResultJson, JsonOptions);
                    if (cached != null)
                        return cached;
                }
                catch
                {
                    // Fall through
                }
            }

            return new AssistantResponse
            {
                SessionId = session.Id,
                Type = "success",
                Message = "تم تنفيذ هذه العملية مسبقاً بنجاح."
            };
        }

        // Check expiration (5 minutes)
        if (pa.IsExpired(DateTime.UtcNow))
        {
            state.PendingAction = null;
            session.SetState(state);
            await _sessionStore.SaveAsync(session, cancellationToken);

            return new AssistantResponse
            {
                SessionId = session.Id,
                Type = "error",
                Message = "انتهت صلاحية العملية السابقة (تجاوزت 5 دقائق)، يرجى إعادة الطلب."
            };
        }

        if (pa.Status != PendingActionStatus.AwaitingConfirmation)
        {
            return new AssistantResponse
            {
                SessionId = session.Id,
                Type = "error",
                Message = "العملية ليست بانتظار التأكيد."
            };
        }

        // Execute the action via existing domain services!
        string successMessage;
        object? responseData = null;

        var shopId = await ResolveShopIdAsync(userId, cancellationToken);

        // عميل جديد اتأكد برقمه: يضاف الأول، وبعدين الخطوة المالية تتنفذ عليه
        if (pa.Intent is AssistantIntent.CreateTransaction or AssistantIntent.RecordPayment
            or AssistantIntent.MarkInstallmentPaid or AssistantIntent.SendReminder)
        {
            await EnsureContactForExecutionAsync(userId, pa, cancellationToken);
        }

        if (pa.Intent == AssistantIntent.CreateTransaction)
        {
            var isInstallment = pa.Payload.IsInstallment == true;
            var req = new CreateTransactionRequest
            {
                ContactId = pa.Payload.ContactId,
                PartyName = pa.Payload.ContactName,
                Type = pa.TransactionType ?? TransactionType.Sale,
                PaymentMethod = pa.PaymentMethod ?? PaymentMethod.Deferred,
                Amount = pa.Payload.Amount ?? 0,
                TransactionDate = DateTime.UtcNow,
                NoteText = pa.Payload.Notes,
                NoteType = !string.IsNullOrWhiteSpace(pa.Payload.Notes) ? NoteType.Text : NoteType.None,
                IsInstallment = isInstallment,
                InstallmentPlanMode = isInstallment
                    ? pa.Payload.InstallmentPlanMode ?? InstallmentPlanMode.Automatic
                    : null,
                InstallmentCount = isInstallment && pa.Payload.InstallmentPlanMode != InstallmentPlanMode.Custom
                    ? pa.Payload.InstallmentsCount
                    : null,
                FirstInstallmentDate = isInstallment && pa.Payload.InstallmentPlanMode != InstallmentPlanMode.Custom
                    ? pa.Payload.FirstInstallmentDate
                    : null,
                Frequency = isInstallment && pa.Payload.InstallmentPlanMode != InstallmentPlanMode.Custom
                    ? pa.Payload.InstallmentFrequency ?? InstallmentFrequency.Monthly
                    : null,
                CustomInstallments = isInstallment && pa.Payload.InstallmentPlanMode == InstallmentPlanMode.Custom
                    ? pa.Payload.CustomInstallments?
                        .Select(c => new CustomInstallmentItem { DueDate = c.DueDate, Amount = c.Amount })
                        .ToList()
                    : null
            };

            var txResponse = await _transactionService.CreateAsync(userId, req, cancellationToken);
            responseData = txResponse;
            var paymentText = isInstallment
                ? $"تقسيط على {txResponse.Installments.Count} أقساط"
                : req.PaymentMethod == PaymentMethod.Deferred ? "آجل" : "نقدي";
            successMessage = $"تم تسجيل العملية بنجاح: {pa.Payload.ContactName} بمبلغ {pa.Payload.Amount:N0} جنيه ({paymentText}).";
        }
        else if (pa.Intent == AssistantIntent.RecordPayment || pa.Intent == AssistantIntent.MarkInstallmentPaid)
        {
            if (pa.Payload.InstallmentId.HasValue)
            {
                var payResult = await _transactionService.MarkInstallmentPaidAsync(userId, pa.Payload.InstallmentId.Value, cancellationToken);
                responseData = payResult;
                successMessage = $"تم سداد القسط رقم {pa.Payload.InstallmentNumber ?? 1} للعميل {pa.Payload.ContactName} بنجاح.";
            }
            else
            {
                var req = new CreateTransactionRequest
                {
                    ContactId = pa.Payload.ContactId,
                    PartyName = pa.Payload.ContactName,
                    Type = TransactionType.InstallmentCollection,
                    PaymentMethod = PaymentMethod.Cash,
                    Amount = pa.Payload.Amount ?? 0,
                    TransactionDate = DateTime.UtcNow
                };

                var colResult = await _transactionService.CreateAsync(userId, req, cancellationToken);
                responseData = colResult;
                successMessage = $"تم تسجيل سداد {pa.Payload.Amount:N0} جنيه من حساب {pa.Payload.ContactName} بنجاح.";
            }
        }
        else if (pa.Intent == AssistantIntent.SendReminder)
        {
            await _reminderScanner.ScanForOwnerAsync(userId, null, cancellationToken);
            var count = pa.Payload.TargetContactIds?.Count ?? 1;
            successMessage = $"تم إرسال التذكيرات بنجاح لـ {count} عميل.";
        }
        else if (pa.Intent == AssistantIntent.CreateContact)
        {
            if (_contactService == null) throw new InvalidOperationException("ContactService not available");
            var req = new CreateContactRequest { Name = pa.Payload.ContactName!, PhoneNumber = pa.Payload.PhoneNumber };
            var created = await _contactService.CreateAsync(userId, req, cancellationToken);
            if (pa.Payload.IsVip == true)
                created = await _contactService.ToggleVipAsync(userId, created.Id, cancellationToken);
            responseData = created;
            var vipSuffix = (pa.Payload.IsVip ?? false) ? " كعميل مميز" : "";
            successMessage = $"تم إضافة العميل «{pa.Payload.ContactName}»{vipSuffix} بنجاح.";
        }
        else if (pa.Intent == AssistantIntent.SetContactVip)
        {
            if (_contactService == null || !pa.Payload.ContactId.HasValue) throw new InvalidOperationException("ContactService or ContactId missing");
            var current = await _contactService.GetByIdAsync(userId, pa.Payload.ContactId.Value, cancellationToken);
            if (current.IsVip != (pa.Payload.IsVip ?? true))
                current = await _contactService.ToggleVipAsync(userId, pa.Payload.ContactId.Value, cancellationToken);
            responseData = current;
            successMessage = (pa.Payload.IsVip ?? true)
                ? $"تم تحويل «{pa.Payload.ContactName}» لعميل مميز بنجاح."
                : $"تم إلغاء تمييز «{pa.Payload.ContactName}» بنجاح.";
        }
        else if (pa.Intent == AssistantIntent.UpdateContactPhone)
        {
            if (_contactService == null || !pa.Payload.ContactId.HasValue) throw new InvalidOperationException("ContactService or ContactId missing");
            var current = await _contactService.GetByIdAsync(userId, pa.Payload.ContactId.Value, cancellationToken);
            var updReq = new UpdateContactRequest { Name = current.Name, PhoneNumber = pa.Payload.PhoneNumber };
            var updated = await _contactService.UpdateAsync(userId, pa.Payload.ContactId.Value, updReq, cancellationToken);
            responseData = updated;
            successMessage = $"تم تحديث رقم «{pa.Payload.ContactName}» إلى {pa.Payload.PhoneNumber} بنجاح.";
        }
        else if (pa.Intent == AssistantIntent.UpdateContactName)
        {
            if (_contactService == null || !pa.Payload.ContactId.HasValue || string.IsNullOrWhiteSpace(pa.Payload.NewName))
                throw new InvalidOperationException("ContactService, ContactId, or NewName missing");
            var updReq = new UpdateContactRequest { Name = pa.Payload.NewName! };
            var updated = await _contactService.UpdateAsync(userId, pa.Payload.ContactId.Value, updReq, cancellationToken);
            responseData = updated;
            successMessage = $"تم تغيير الاسم من «{pa.Payload.ContactName}» إلى «{pa.Payload.NewName}» بنجاح.";
        }
        else if (pa.Intent == AssistantIntent.DeleteTransaction)
        {
            if (!pa.Payload.TransactionId.HasValue) throw new InvalidOperationException("TransactionId missing");
            await _transactionService.DeactivateAsync(userId, pa.Payload.TransactionId.Value, cancellationToken);
            successMessage = $"تم حذف العملية للعميل {pa.Payload.ContactName ?? "غير محدد"} بنجاح. الأقساط غير المدفوعة تم إلغاؤها.";
        }
        else
        {
            successMessage = "تم تنفيذ العملية بنجاح.";
        }

        // Mark executed and retain for 10 minutes (Rule #2)
        pa.Status = PendingActionStatus.Executed;
        pa.Executed = true;
        pa.ExecutedAt = DateTime.UtcNow;

        AssistantResponse finalResponse;

        if (state.Chain != null && state.Chain.CurrentIndex < state.Chain.Steps.Count)
        {
            // خطوة من السلسلة خلصت بالتأكيد — علّمها وكمل اللي بعدها على طول.
            // بنعيد جلب العملاء عشان أي عميل اتضاف في الخطوة دي يظهر للي بعدها.
            var doneStep = state.Chain.Steps[state.Chain.CurrentIndex];
            doneStep.Status = "done";
            doneStep.ResultMessage = successMessage;
            state.Chain.CurrentIndex++;
            state.PendingAction = null;

            (var freshContacts, _) = await _unitOfWork.Contacts.GetPagedByOwnerAsync(userId, 1, 500, null, cancellationToken);
            var freshLookups = freshContacts
                .Select(c => new ContactLookupDto { Id = c.Id, Name = c.Name, PhoneNumber = c.PhoneNumber })
                .ToList();

            finalResponse = await AdvanceChainAsync(
                state, freshLookups, shopId, userId, cancellationToken, successMessage);
            finalResponse.SessionId = session.Id;
            if (finalResponse.Data == null)
                finalResponse.Data = responseData;

            // لو السلسلة خلصت، رجّع الـ PendingAction المنفذة عشان idempotency التأكيد المكرر
            if (state.Chain == null && state.PendingAction == null)
                state.PendingAction = pa;
        }
        else
        {
            finalResponse = new AssistantResponse
            {
                SessionId = session.Id,
                Type = "success",
                Message = successMessage,
                Data = responseData
            };
        }

        pa.ExecutionResultJson = JsonSerializer.Serialize(finalResponse, JsonOptions);
        session.SetState(state);
        session.AppendMessage("assistant", finalResponse.Message, _options.MaxHistoryMessages);

        // Optimistic concurrency check will trigger DbUpdateConcurrencyException if concurrent confirm occurred
        await _sessionStore.SaveAsync(session, cancellationToken);

        return finalResponse;
    }

    public async Task<AssistantResponse> CancelAsync(
        Guid userId,
        Guid sessionId,
        Guid actionId,
        CancellationToken cancellationToken = default)
    {
        var session = await _sessionStore.GetAsync(sessionId, userId, cancellationToken);
        if (session == null)
            throw new NotFoundException("الجلسة غير موجودة");

        var state = session.GetState();

        if (state.PendingAction == null || state.PendingAction.ActionId != actionId)
        {
            return new AssistantResponse
            {
                SessionId = session.Id,
                Type = "error",
                Message = "العملية المعلّقة غير موجودة أو تم إلغاؤها بالفعل."
            };
        }

        state.PendingAction.Status = PendingActionStatus.Cancelled;
        state.PendingAction = null;

        var cancelledSteps = state.Chain != null ? ToStepDtos(state.Chain) : null;
        CancelChain(state);
        if (cancelledSteps != null)
        {
            foreach (var step in cancelledSteps.Where(x => x.Status is "pending" or "collecting" or "awaiting_confirmation"))
                step.Status = "cancelled";
        }

        session.SetState(state);
        session.AppendMessage("assistant", "تم إلغاء العملية بناءً على طلبك.", _options.MaxHistoryMessages);

        await _sessionStore.SaveAsync(session, cancellationToken);

        return new AssistantResponse
        {
            SessionId = session.Id,
            Type = "cancelled",
            Message = "تم إلغاء العملية بنجاح.",
            Steps = cancelledSteps
        };
    }

    public async Task EndSessionAsync(Guid userId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        await _sessionStore.DeleteAsync(sessionId, userId, cancellationToken);
    }

    private async Task<Guid> ResolveShopIdAsync(Guid userId, CancellationToken ct)
    {
        var shop = await _unitOfWork.Shops.GetByOwnerIdAsync(userId, ct);
        return shop?.Id ?? userId;
    }

    private async Task<AssistantResponse> SaveSessionAndReturnAsync(
        AssistantSession session,
        SessionState state,
        string userText,
        AssistantResponse response,
        CancellationToken ct)
    {
        session.SetState(state);
        session.AppendMessage("user", userText, _options.MaxHistoryMessages);
        session.AppendMessage("assistant", response.Message, _options.MaxHistoryMessages);

        await _sessionStore.SaveAsync(session, ct);
        return response;
    }

    private static AssistantResponse SaveAndReturn(
        AssistantSession session,
        SessionState state,
        string userText,
        AssistantResponse response)
    {
        session.SetState(state);
        session.AppendMessage("user", userText);
        session.AppendMessage("assistant", response.Message);
        return response;
    }

    // ───────────────────────── Handlers for new intents (Phase 2) ─────────────────────────

    private AssistantResponse HandleCreateContact(SessionState state, ParsedCommand parsed, List<ContactLookupDto> contacts)
    {
        var pa = new PendingAction
        {
            ActionId = Guid.NewGuid(),
            Intent = AssistantIntent.CreateContact,
            Status = PendingActionStatus.Collecting,
            ExpiresAt = DateTime.UtcNow.AddMinutes(_options.PendingActionMinutes),
            Payload = new PendingActionPayload
            {
                ContactName = parsed.ContactName?.Trim(),
                PhoneNumber = parsed.PhoneNumber?.Trim(),
                IsVip = parsed.IsVip ?? false
            }
        };

        // اسم ناقص أو رقم مكتوب غلط = سؤال؛ من غير رقم أصلاً الإضافة مسموحة
        return ContinuePendingAction(state, pa, contacts);
    }

    private AssistantResponse HandleSetContactVip(SessionState state, ParsedCommand parsed, List<ContactLookupDto> contacts)
    {
        if (string.IsNullOrWhiteSpace(parsed.ContactName))
            return new AssistantResponse { Type = "question", Message = "اسم العميل اللي تحب تغيّر حالته؟" };

        var match = ArabicTextNormalizer.MatchContact(parsed.ContactName, contacts);
        if (match.IsAmbiguous)
        {
            state.PendingChoice = new PendingChoice
            {
                Prompt = "لقيت أكتر من عميل بالاسم ده، تقصد مين؟",
                Intent = AssistantIntent.SetContactVip,
                Options = match.AmbiguousMatches.Select((c, i) => new ChoiceOption { Index = i + 1, Id = c.Id, Name = c.Name }).ToList()
            };
            return new AssistantResponse { Type = "clarification", Message = state.PendingChoice.Prompt, Options = state.PendingChoice.Options.Select(o => $"{o.Index}. {o.Name}").ToList() };
        }

        if (!match.HasMatch)
            return new AssistantResponse { Type = "answer", Message = $"مش لاقي عميل باسم «{parsed.ContactName}»." };

        var vipa = new PendingAction
        {
            ActionId = Guid.NewGuid(),
            Intent = AssistantIntent.SetContactVip,
            Status = PendingActionStatus.Collecting,
            ExpiresAt = DateTime.UtcNow.AddMinutes(_options.PendingActionMinutes),
            Payload = new PendingActionPayload { ContactId = match.MatchedContact!.Id, ContactName = match.MatchedContact.Name, IsVip = parsed.IsVip ?? true }
        };
        return ContinuePendingAction(state, vipa, contacts);
    }

    private AssistantResponse HandleUpdateContactPhone(SessionState state, ParsedCommand parsed, List<ContactLookupDto> contacts)
    {
        if (string.IsNullOrWhiteSpace(parsed.ContactName))
            return new AssistantResponse { Type = "question", Message = "اسم العميل اللي تحب تعدّل رقمه؟" };

        var match = ArabicTextNormalizer.MatchContact(parsed.ContactName, contacts);
        if (match.IsAmbiguous)
        {
            state.PendingChoice = new PendingChoice { Prompt = "لقيت أكتر من عميل بالاسم ده، تقصد مين؟", Intent = AssistantIntent.UpdateContactPhone, Options = match.AmbiguousMatches.Select((c, i) => new ChoiceOption { Index = i + 1, Id = c.Id, Name = c.Name }).ToList() };
            return new AssistantResponse { Type = "clarification", Message = state.PendingChoice.Prompt, Options = state.PendingChoice.Options.Select(o => $"{o.Index}. {o.Name}").ToList() };
        }

        if (!match.HasMatch)
            return new AssistantResponse { Type = "answer", Message = $"مش لاقي عميل باسم «{parsed.ContactName}»." };

        var phonepa = new PendingAction
        {
            ActionId = Guid.NewGuid(),
            Intent = AssistantIntent.UpdateContactPhone,
            Status = PendingActionStatus.Collecting,
            ExpiresAt = DateTime.UtcNow.AddMinutes(_options.PendingActionMinutes),
            Payload = new PendingActionPayload { ContactId = match.MatchedContact!.Id, ContactName = match.MatchedContact.Name, PhoneNumber = parsed.PhoneNumber?.Trim() }
        };

        return ContinuePendingAction(state, phonepa, contacts);
    }

    private AssistantResponse HandleUpdateContactName(SessionState state, ParsedCommand parsed, List<ContactLookupDto> contacts)
    {
        if (string.IsNullOrWhiteSpace(parsed.ContactName))
            return new AssistantResponse { Type = "question", Message = "اسم العميل الحالي إيه؟" };

        var match = ArabicTextNormalizer.MatchContact(parsed.ContactName, contacts);
        if (match.IsAmbiguous)
        {
            state.PendingChoice = new PendingChoice { Prompt = "لقيت أكتر من عميل بالاسم ده، تقصد مين؟", Intent = AssistantIntent.UpdateContactName, Options = match.AmbiguousMatches.Select((c, i) => new ChoiceOption { Index = i + 1, Id = c.Id, Name = c.Name }).ToList() };
            return new AssistantResponse { Type = "clarification", Message = state.PendingChoice.Prompt, Options = state.PendingChoice.Options.Select(o => $"{o.Index}. {o.Name}").ToList() };
        }

        if (!match.HasMatch)
            return new AssistantResponse { Type = "answer", Message = $"مش لاقي عميل باسم «{parsed.ContactName}»." };

        var namepa = new PendingAction
        {
            ActionId = Guid.NewGuid(),
            Intent = AssistantIntent.UpdateContactName,
            Status = PendingActionStatus.Collecting,
            ExpiresAt = DateTime.UtcNow.AddMinutes(_options.PendingActionMinutes),
            Payload = new PendingActionPayload { ContactId = match.MatchedContact!.Id, ContactName = match.MatchedContact.Name, NewName = parsed.NewName?.Trim() }
        };

        return ContinuePendingAction(state, namepa, contacts);
    }

    private async Task<AssistantResponse> HandleDeleteTransactionAsync(SessionState state, ParsedCommand parsed, List<ContactLookupDto> contacts, Guid userId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(parsed.ContactName) && !parsed.TransactionId.HasValue)
            return new AssistantResponse { Type = "question", Message = "اسم الطرف في العملية اللي تحب تمسحها؟" };

        TransactionResponse? txDetails = null;
        if (parsed.TransactionId.HasValue)
        {
            try { txDetails = await _transactionService.GetByIdAsync(userId, parsed.TransactionId.Value, ct); }
            catch { txDetails = null; }
        }

        if (txDetails == null && !string.IsNullOrWhiteSpace(parsed.ContactName))
        {
            var match = ArabicTextNormalizer.MatchContact(parsed.ContactName, contacts);
            if (match.HasMatch)
            {
                try
                {
                    var page = await _transactionService.GetPagedAsync(
                        userId, 1, 1, contactId: match.MatchedContact!.Id, cancellationToken: ct);
                    txDetails = page.Items.FirstOrDefault();
                }
                catch { txDetails = null; }
            }
        }

        var delpa = new PendingAction
        {
            ActionId = Guid.NewGuid(),
            Intent = AssistantIntent.DeleteTransaction,
            Status = PendingActionStatus.Collecting,
            ExpiresAt = DateTime.UtcNow.AddMinutes(_options.PendingActionMinutes),
            Payload = new PendingActionPayload
            {
                ContactName = txDetails?.PartyName ?? parsed.ContactName,
                TransactionId = txDetails?.Id ?? parsed.TransactionId,
                Amount = txDetails?.Amount ?? parsed.Amount,
                DueDate = txDetails?.TransactionDate
            }
        };

        state.PendingAction = delpa;
        return BuildConfirmationCard(delpa);
    }

    /// <summary>
    /// Basic keyword/regex fallback for common Egyptian Arabic queries
    /// when Gemini is unavailable or returns Unknown intent.
    /// </summary>
    private static ParsedCommand? TryFallbackPatternMatching(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var normalized = ArabicTextNormalizer.Normalize(text);

        // ── Sales today ──────────────────────────────────────────────────────────
        if (normalized.Contains("مبيعات") &&
            (normalized.Contains("نهارده") || normalized.Contains("اليوم") || normalized.Contains("النهارده")))
            return new ParsedCommand { Intent = AssistantIntent.SalesToday, FollowUpType = FollowUpType.None, Confidence = 0.9 };

        // ── Total debts ──────────────────────────────────────────────────────────
        if (normalized.Contains("ديون") || normalized.Contains("اجمالي الديون") || normalized.Contains("برة كام"))
            return new ParsedCommand { Intent = AssistantIntent.TotalDebts, FollowUpType = FollowUpType.None, Confidence = 0.85 };

        // ── Overdue installments ─────────────────────────────────────────────────
        if ((normalized.Contains("قسط") || normalized.Contains("اقساط")) &&
            (normalized.Contains("متاخر") || normalized.Contains("متأخر") || normalized.Contains("فاتت")))
            return new ParsedCommand { Intent = AssistantIntent.ListOverdueInstallments, FollowUpType = FollowUpType.None, Confidence = 0.9 };

        // ── Due today ────────────────────────────────────────────────────────────
        if ((normalized.Contains("قسط") || normalized.Contains("اقساط")) &&
            (normalized.Contains("نهارده") || normalized.Contains("اليوم") || normalized.Contains("النهارده")))
            return new ParsedCommand { Intent = AssistantIntent.ListDueToday, FollowUpType = FollowUpType.None, Confidence = 0.9 };

        // ── Contact balance lookup: "فلان عليه كام / دين فلان" ──────────────────
        if (normalized.Contains("عليه") || normalized.Contains("عليها") || normalized.Contains("دين"))
            return new ParsedCommand { Intent = AssistantIntent.ContactBalance, FollowUpType = FollowUpType.None, Confidence = 0.7 };

        // ── Cancel ───────────────────────────────────────────────────────────────
        if (normalized.Contains("الغاء") || normalized.Contains("سيبك") ||
            normalized.Contains("لا عادي") || normalized.Contains("بلاش"))
            return new ParsedCommand { Intent = AssistantIntent.Unknown, FollowUpType = FollowUpType.CancelPending, Confidence = 0.8 };

        return null;
    }
}
