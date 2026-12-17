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
            return AssistantSpokenTextBuilder.EnsureSpokenText(new AssistantResponse
            {
                Type = "error",
                Message = "نص الأمر مطلوب."
            });
        }

        if (text.Length > _options.MaxTextLength)
        {
            return AssistantSpokenTextBuilder.EnsureSpokenText(new AssistantResponse
            {
                Type = "error",
                Message = $"طول النص يتجاوز الحد المسموح به ({_options.MaxTextLength} حرف)."
            });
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

        // 1.5 Daily command limit (trial guard) + usage log, before any Gemini call.
        // Audit/usage logging is best-effort: a logging failure must never break the assistant.
        if (_options.DailyCommandLimit > 0)
        {
            var acceptedToday = await CountAcceptedCommandsTodayAsync(userId, cancellationToken);
            if (acceptedToday >= _options.DailyCommandLimit)
            {
                await LogCommandAsync(userId, session.Id, AssistantLogResult.RateLimited, cancellationToken);
                var limitResponse = new AssistantResponse
                {
                    SessionId = session.Id,
                    SessionReset = sessionReset,
                    Type = "error",
                    Message = $"وصلت للحد اليومي لأوامر يا ميزان ({_options.DailyCommandLimit} أمر). جرّب تاني بكرة، أو كمّل شغلك من شاشات التطبيق عادي."
                };
                return await SaveSessionAndReturnAsync(session, state, text, limitResponse, cancellationToken);
            }
        }

        await LogCommandAsync(userId, session.Id, AssistantLogResult.Accepted, cancellationToken);

        var shopId = await ResolveShopIdAsync(userId, cancellationToken);

        // 2. Prepare Lightweight Context
        var egyptToday = EgyptTime.TodayLocal();
        (var contactsList, _) = await _unitOfWork.Contacts.GetPagedByOwnerAsync(userId, 1, 500, null, cancellationToken);
        var contactLookups = contactsList.Select(c => new ContactLookupDto { Id = c.Id, Name = c.Name }).ToList();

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

        // 3. Plan: strict local read-only phrases first (no Gemini cost),
        //    everything else goes to Gemini tool-calling exactly as before.
        var localParsed = state.PendingAction == null && state.PendingChoice == null
            ? AssistantLocalCommandParser.TryParse(text)
            : null;

        var plan = localParsed != null
            ? new AssistantPlan { Action = localParsed }
            : await _geminiClient.PlanAsync(text, assistantContext, history, state, cancellationToken);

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
            return new AssistantResponse
            {
                Type = "cancelled",
                Message = "تم إلغاء العملية المعلّقة بناءً على طلبك."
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

        if (parsed.Amount.HasValue && parsed.Amount.Value > 0)
        {
            pa.Payload.Amount = parsed.Amount.Value;
            pa.MissingFields.Remove("Amount");
        }

        if (!string.IsNullOrWhiteSpace(parsed.ContactName))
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
                pa.Payload.ContactName = match.MatchedContact!.Name;
                pa.MissingFields.Remove("ContactName");
            }
            else
            {
                pa.Payload.ContactName = parsed.ContactName;
                pa.MissingFields.Remove("ContactName");
            }
        }

        if (parsed.DueDate.HasValue)
        {
            pa.Payload.DueDate = parsed.DueDate.Value;
            pa.MissingFields.Remove("DueDate");
        }

        // Check if all fields are now satisfied
        if (pa.MissingFields.Count > 0)
        {
            var nextMissing = pa.MissingFields[0];
            var questionMsg = nextMissing switch
            {
                "Amount" => "كام المبلغ؟",
                "ContactName" => "مين الطرف أو العميل؟",
                _ => $"يرجى تحديد {nextMissing}."
            };
            return new AssistantResponse
            {
                Type = "question",
                Message = questionMsg
            };
        }

        // All fields ready -> transition to AwaitingConfirmation
        return BuildConfirmationCard(pa);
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

        if (parsed.Amount.HasValue && parsed.Amount.Value > 0)
        {
            pa.Payload.Amount = parsed.Amount.Value;
        }

        if (!string.IsNullOrWhiteSpace(parsed.ContactName))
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
                pa.Payload.ContactName = match.MatchedContact!.Name;
            }
            else
            {
                pa.Payload.ContactName = parsed.ContactName;
            }
        }

        if (parsed.DueDate.HasValue)
        {
            pa.Payload.DueDate = parsed.DueDate.Value;
        }

        if (parsed.TransactionType.HasValue)
        {
            pa.TransactionType = parsed.TransactionType.Value;
        }

        if (parsed.PaymentMethod.HasValue)
        {
            pa.PaymentMethod = parsed.PaymentMethod.Value;
        }

        return BuildConfirmationCard(pa);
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

        var previewNames = string.Join("، ", contactNames.Take(3)) + (contactNames.Count > 3 ? $" و {contactNames.Count - 3} آخرين" : "");
        var summary = $"إرسال تذكيرات بمواعيد الأقساط لـ {contactNames.Count} عميل ({previewNames})";

        return new AssistantResponse
        {
            Type = "confirmation",
            Message = $"جاهز لإرسال تذكيرات لـ {contactNames.Count} عميل ({previewNames}). هل تريد التأكيد؟",
            PendingAction = new PendingActionDto
            {
                ActionId = pa.ActionId,
                Intent = pa.Intent.ToString(),
                Summary = summary,
                ExpiresAt = pa.ExpiresAt
            }
        };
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
                return HandleCreateContact(state, parsed);

            case AssistantIntent.SetContactVip:
                return HandleSetContactVip(state, parsed, contacts);

            case AssistantIntent.UpdateContactPhone:
                return HandleUpdateContactPhone(state, parsed, contacts);

            case AssistantIntent.UpdateContactName:
                return HandleUpdateContactName(state, parsed, contacts);

            case AssistantIntent.DeleteTransaction:
                return await HandleDeleteTransactionAsync(state, parsed, userId, cancellationToken);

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
            TransactionType = parsed.TransactionType ?? TransactionType.Sale,
            PaymentMethod = parsed.PaymentMethod ?? PaymentMethod.Deferred,
            Status = PendingActionStatus.Collecting,
            ExpiresAt = DateTime.UtcNow.AddMinutes(_options.PendingActionMinutes),
            Payload = new PendingActionPayload
            {
                Amount = parsed.Amount,
                Notes = parsed.Notes,
                DueDate = parsed.DueDate
            }
        };

        if (string.IsNullOrWhiteSpace(parsed.ContactName))
        {
            pa.MissingFields.Add("ContactName");
        }
        else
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
                pa.Payload.ContactName = match.MatchedContact!.Name;
            }
            else
            {
                pa.Payload.ContactName = parsed.ContactName;
            }
        }

        if (!parsed.Amount.HasValue || parsed.Amount.Value <= 0)
        {
            pa.MissingFields.Add("Amount");
        }

        state.PendingAction = pa;

        if (pa.MissingFields.Contains("ContactName"))
        {
            return new AssistantResponse
            {
                Type = "question",
                Message = "مين العميل أو الطرف اللي أخد البضاعة؟"
            };
        }

        if (pa.MissingFields.Contains("Amount"))
        {
            return new AssistantResponse
            {
                Type = "question",
                Message = "كام المبلغ؟"
            };
        }

        return BuildConfirmationCard(pa);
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
                Notes = parsed.Notes
            }
        };

        if (string.IsNullOrWhiteSpace(parsed.ContactName))
        {
            pa.MissingFields.Add("ContactName");
        }
        else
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
                pa.Payload.ContactName = match.MatchedContact!.Name;
            }
            else
            {
                pa.Payload.ContactName = parsed.ContactName;
            }
        }

        if (!parsed.Amount.HasValue || parsed.Amount.Value <= 0)
        {
            pa.MissingFields.Add("Amount");
        }

        state.PendingAction = pa;

        if (pa.MissingFields.Contains("ContactName"))
        {
            return new AssistantResponse
            {
                Type = "question",
                Message = "سداد لمين من العملاء؟"
            };
        }

        if (pa.MissingFields.Contains("Amount"))
        {
            return new AssistantResponse
            {
                Type = "question",
                Message = "كام المبلغ المدفوع؟"
            };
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

        return BuildConfirmationCard(pa);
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

        var match = ArabicTextNormalizer.MatchContact(parsed.ContactName, contacts);
        if (match.IsAmbiguous)
        {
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

        if (!match.HasMatch)
        {
            return new AssistantResponse
            {
                Type = "clarification",
                Message = $"لم أتمكن من العثور على عميل باسم «{parsed.ContactName}»."
            };
        }

        var contact = match.MatchedContact!;
        var pa = new PendingAction
        {
            ActionId = Guid.NewGuid(),
            Intent = AssistantIntent.SendReminder,
            Status = PendingActionStatus.AwaitingConfirmation,
            ExpiresAt = DateTime.UtcNow.AddMinutes(_options.PendingActionMinutes),
            Payload = new PendingActionPayload
            {
                ContactId = contact.Id,
                ContactName = contact.Name
            }
        };

        state.PendingAction = pa;

        var summary = $"إرسال تذكير للعميل {contact.Name} بموعد القسط المستحق.";
        return new AssistantResponse
        {
            Type = "confirmation",
            Message = $"جاهز لإرسال تذكير للعميل {contact.Name}. هل تريد التأكيد؟",
            PendingAction = new PendingActionDto
            {
                ActionId = pa.ActionId,
                Intent = pa.Intent.ToString(),
                Summary = summary,
                ContactName = contact.Name,
                ExpiresAt = pa.ExpiresAt
            }
        };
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
            var isDeferred = pa.PaymentMethod == PaymentMethod.Deferred;
            var typeText = isDeferred ? "آجل" : "نقدي";
            summary = $"تسجيل بيع ({typeText}) للعميل {contact} بمبلغ {amountFormatted} جنيه.";
            promptMessage = $"سجّل إن {contact} أخد بضاعة بـ {amountFormatted} جنيه ({typeText})؟ اضغط تأكيد للتنفيذ.";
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
                ExpiresAt = pa.ExpiresAt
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
            return AssistantSpokenTextBuilder.EnsureSpokenText(new AssistantResponse
            {
                SessionId = session.Id,
                Type = "error",
                Message = "العملية المعلّقة غير موجودة أو تم إلغاؤها."
            });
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
                        return AssistantSpokenTextBuilder.EnsureSpokenText(cached);
                }
                catch
                {
                    // Fall through
                }
            }

            return AssistantSpokenTextBuilder.EnsureSpokenText(new AssistantResponse
            {
                SessionId = session.Id,
                Type = "success",
                Message = "تم تنفيذ هذه العملية مسبقاً بنجاح."
            });
        }

        // Check expiration (5 minutes)
        if (pa.IsExpired(DateTime.UtcNow))
        {
            state.PendingAction = null;
            session.SetState(state);
            await _sessionStore.SaveAsync(session, cancellationToken);

            return AssistantSpokenTextBuilder.EnsureSpokenText(new AssistantResponse
            {
                SessionId = session.Id,
                Type = "error",
                Message = "انتهت صلاحية العملية السابقة (تجاوزت 5 دقائق)، يرجى إعادة الطلب."
            });
        }

        if (pa.Status != PendingActionStatus.AwaitingConfirmation)
        {
            return AssistantSpokenTextBuilder.EnsureSpokenText(new AssistantResponse
            {
                SessionId = session.Id,
                Type = "error",
                Message = "العملية ليست بانتظار التأكيد."
            });
        }

        // Execute the action via existing domain services!
        string successMessage;
        object? responseData = null;

        var shopId = await ResolveShopIdAsync(userId, cancellationToken);

        if (pa.Intent == AssistantIntent.CreateTransaction)
        {
            var req = new CreateTransactionRequest
            {
                ContactId = pa.Payload.ContactId,
                PartyName = pa.Payload.ContactName,
                Type = pa.TransactionType ?? TransactionType.Sale,
                PaymentMethod = pa.PaymentMethod ?? PaymentMethod.Deferred,
                Amount = pa.Payload.Amount ?? 0,
                TransactionDate = DateTime.UtcNow,
                NoteText = pa.Payload.Notes,
                NoteType = !string.IsNullOrWhiteSpace(pa.Payload.Notes) ? NoteType.Text : NoteType.None
            };

            var txResponse = await _transactionService.CreateAsync(userId, req, cancellationToken);
            responseData = txResponse;
            var paymentText = req.PaymentMethod == PaymentMethod.Deferred ? "آجل" : "نقدي";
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

        var finalResponse = AssistantSpokenTextBuilder.EnsureSpokenText(new AssistantResponse
        {
            SessionId = session.Id,
            Type = "success",
            Message = successMessage,
            Data = responseData
        });

        // Audit: safe summary only (intent + confirmation method, no names/phones/amounts).
        await LogExecutedActionAsync(userId, session.Id, pa, cancellationToken);

        pa.ExecutionResultJson = JsonSerializer.Serialize(finalResponse, JsonOptions);
        session.SetState(state);
        session.AppendMessage("assistant", successMessage, _options.MaxHistoryMessages);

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
            return AssistantSpokenTextBuilder.EnsureSpokenText(new AssistantResponse
            {
                SessionId = session.Id,
                Type = "error",
                Message = "العملية المعلّقة غير موجودة أو تم إلغاؤها بالفعل."
            });
        }

        state.PendingAction.Status = PendingActionStatus.Cancelled;
        state.PendingAction = null;

        session.SetState(state);
        session.AppendMessage("assistant", "تم إلغاء العملية بناءً على طلبك.", _options.MaxHistoryMessages);

        await _sessionStore.SaveAsync(session, cancellationToken);

        return AssistantSpokenTextBuilder.EnsureSpokenText(new AssistantResponse
        {
            SessionId = session.Id,
            Type = "cancelled",
            Message = "تم إلغاء العملية بنجاح."
        });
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

    // ───────────────────────── Audit / usage log (Sprint 2) ─────────────────────────
    // Best-effort by design: a logging failure is warned, never breaks the assistant.
    // No command text, contact names, phone numbers, or amounts are stored.

    private async Task<int> CountAcceptedCommandsTodayAsync(Guid userId, CancellationToken ct)
    {
        try
        {
            var todayLocal = EgyptTime.TodayLocal();
            var (startUtc, endUtcExclusive) = EgyptTime.LocalDateRangeToUtc(todayLocal, todayLocal);
            return await _unitOfWork.AssistantActionLogs.CountAcceptedCommandsAsync(
                userId, startUtc, endUtcExclusive, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Assistant usage count failed for user {UserId}; allowing command", userId);
            return 0;
        }
    }

    private async Task LogCommandAsync(
        Guid userId,
        Guid sessionId,
        AssistantLogResult result,
        CancellationToken ct)
    {
        var log = AssistantActionLog.CreateCommand(userId, sessionId, result);
        try
        {
            await _unitOfWork.AssistantActionLogs.AddAsync(log, ct);
            await _unitOfWork.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            _unitOfWork.AssistantActionLogs.Detach(log);
            _logger.LogWarning(ex, "Assistant command log failed for user {UserId}", userId);
        }
    }

    private async Task LogExecutedActionAsync(
        Guid userId,
        Guid sessionId,
        PendingAction pa,
        CancellationToken ct)
    {
        var log = AssistantActionLog.CreateExecutedAction(
            userId,
            sessionId,
            pa.ActionId,
            pa.Intent.ToString(),
            $"تم تنفيذ فعل المساعد {pa.Intent} بعد التأكيد.",
            confirmationMethod: "confirmation_card");
        try
        {
            await _unitOfWork.AssistantActionLogs.AddAsync(log, ct);
            await _unitOfWork.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            _unitOfWork.AssistantActionLogs.Detach(log);
            _logger.LogWarning(ex, "Assistant audit log failed for user {UserId}, action {ActionId}", userId, pa.ActionId);
        }
    }

    private async Task<AssistantResponse> SaveSessionAndReturnAsync(
        AssistantSession session,
        SessionState state,
        string userText,
        AssistantResponse response,
        CancellationToken ct)
    {
        AssistantSpokenTextBuilder.EnsureSpokenText(response);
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
        AssistantSpokenTextBuilder.EnsureSpokenText(response);
        session.SetState(state);
        session.AppendMessage("user", userText);
        session.AppendMessage("assistant", response.Message);
        return response;
    }

    // ───────────────────────── Handlers for new intents (Phase 2) ─────────────────────────

    private AssistantResponse HandleCreateContact(SessionState state, ParsedCommand parsed)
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

        if (string.IsNullOrWhiteSpace(pa.Payload.ContactName))
        {
            pa.MissingFields.Add("ContactName");
            state.PendingAction = pa;
            return new AssistantResponse { Type = "question", Message = "اسم العميل الجديد إيه؟" };
        }

        state.PendingAction = pa;
        return BuildConfirmationCard(pa);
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
        state.PendingAction = vipa;
        return BuildConfirmationCard(vipa);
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

        if (string.IsNullOrWhiteSpace(phonepa.Payload.PhoneNumber))
        {
            phonepa.MissingFields.Add("PhoneNumber");
            state.PendingAction = phonepa;
            return new AssistantResponse { Type = "question", Message = "الرقم الجديد إيه؟" };
        }

        state.PendingAction = phonepa;
        return BuildConfirmationCard(phonepa);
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

        if (string.IsNullOrWhiteSpace(namepa.Payload.NewName))
        {
            namepa.MissingFields.Add("NewName");
            state.PendingAction = namepa;
            return new AssistantResponse { Type = "question", Message = "الاسم الجديد إيه؟" };
        }

        state.PendingAction = namepa;
        return BuildConfirmationCard(namepa);
    }

    private async Task<AssistantResponse> HandleDeleteTransactionAsync(SessionState state, ParsedCommand parsed, Guid userId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(parsed.ContactName) && !parsed.TransactionId.HasValue)
            return new AssistantResponse { Type = "question", Message = "اسم الطرف في العملية اللي تحب تمسحها؟" };

        TransactionResponse? txDetails = null;
        if (parsed.TransactionId.HasValue)
        {
            try { txDetails = await _transactionService.GetByIdAsync(userId, parsed.TransactionId.Value, ct); }
            catch { txDetails = null; }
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
