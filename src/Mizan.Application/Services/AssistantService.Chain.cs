using System.Text.Json;
using Microsoft.Extensions.Logging;
using Mizan.Application.DTOs.Assistant;
using Mizan.Core.Entities;
using Mizan.Core.Enums;

namespace Mizan.Application.Services;

/// <summary>
/// عقل المدير متعدد المهام: طلب فيه كذا مهمة بيتحول لسلسلة خطوات (تشيك ليست)
/// بتتنفذ بالترتيب. خطوات القراءة بتخلص على طول، وكل خطوة كتابة/مالية بتقف
/// عند بطاقة التأكيد الحالية (PendingAction)، وبعد تأكيدها السلسلة بتكمل للي بعدها.
/// </summary>
public partial class AssistantService
{
    private const int MaxChainSteps = 10;

    private async Task<AssistantResponse> StartChainAsync(
        SessionState state,
        AssistantPlan plan,
        List<ContactLookupDto> contacts,
        Guid shopId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var steps = BuildChainSteps(plan);
        state.Chain = new TaskChain { Steps = steps, CurrentIndex = 0 };
        state.PendingAction = null;
        state.PendingChoice = null;

        return await AdvanceChainAsync(state, contacts, shopId, userId, cancellationToken, prefixMessage: null);
    }

    /// <summary>
    /// تشغيل السلسلة من الخطوة الحالية لحد ما تقف عند سؤال/تأكيد أو تخلص كلها.
    /// </summary>
    private async Task<AssistantResponse> AdvanceChainAsync(
        SessionState state,
        List<ContactLookupDto> contacts,
        Guid shopId,
        Guid userId,
        CancellationToken cancellationToken,
        string? prefixMessage)
    {
        var chain = state.Chain;
        if (chain == null)
        {
            return new AssistantResponse
            {
                Type = "answer",
                Message = prefixMessage ?? "مفيش مهام شغالة حالياً."
            };
        }

        var messages = new List<string>();
        if (!string.IsNullOrWhiteSpace(prefixMessage))
            messages.Add(prefixMessage.Trim());

        while (chain.CurrentIndex < chain.Steps.Count)
        {
            var step = chain.Steps[chain.CurrentIndex];

            AssistantResponse stepResponse;
            try
            {
                stepResponse = step.ToolName != null
                    ? await ExecuteOneToolAsync(ToToolCall(step), state, contacts, shopId, userId, cancellationToken)
                    : await HandleDirectIntentAsync(
                        null!, state, ToParsedCommand(step), contacts, shopId, userId, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Chain step failed: {Title}", step.Title);
                step.Status = "failed";
                step.ResultMessage = "حصلت مشكلة في الخطوة دي.";
                messages.Add($"⚠️ {step.Title}: حصلت مشكلة ومكملتش.");
                chain.CurrentIndex++;
                continue;
            }

            if (stepResponse.Type is "confirmation" or "question" or "clarification")
            {
                // وقفنا هنا: مستنيين تأكيد/إجابة صاحب المحل قبل ما نكمل
                step.Status = stepResponse.Type == "confirmation"
                    ? "awaiting_confirmation"
                    : "collecting";
                stepResponse.Steps = ToStepDtos(chain);
                if (messages.Count > 0)
                    stepResponse.Message = string.Join("\n", messages) + "\n" + stepResponse.Message;
                return stepResponse;
            }

            // خطوة خلصت (قراءة أو إجراء من غير تأكيد) — كمّل للي بعدها
            step.Status = stepResponse.Type == "error" ? "failed" : "done";
            step.ResultMessage = stepResponse.Message;
            if (!string.IsNullOrWhiteSpace(stepResponse.Message))
                messages.Add(stepResponse.Message);
            chain.CurrentIndex++;
        }

        var finalSteps = ToStepDtos(chain);
        var anyFailed = chain.Steps.Any(s => s.Status == "failed");
        state.Chain = null;

        return new AssistantResponse
        {
            Type = anyFailed ? "answer" : "success",
            Message = messages.Count > 0
                ? string.Join("\n", messages)
                : "خلصت كل المهام المطلوبة.",
            Steps = finalSteps
        };
    }

    private List<TaskChainStep> BuildChainSteps(AssistantPlan plan)
    {
        var steps = new List<TaskChainStep>();

        if (plan.OrderedItems.Count > 0)
        {
            foreach (var item in plan.OrderedItems)
            {
                if (item.Tool != null)
                    steps.Add(ToolStep(item.Tool));
                else if (item.Action != null)
                    steps.Add(ActionStep(item.Action));
            }
        }
        else
        {
            // ترتيب احتياطي للمسارات القديمة: القراءة الأول وبعدين الكتابة بالترتيب
            steps.AddRange(plan.Tools.Select(ToolStep));
            steps.AddRange(plan.EffectiveActions().Select(ActionStep));
        }

        return steps.Take(MaxChainSteps).ToList();
    }

    private static TaskChainStep ToolStep(ToolCall call) => new()
    {
        Title = ToolTitle(call.Name),
        Agent = ToolAgent(call.Name),
        Status = "pending",
        ToolName = call.Name,
        ToolArgsJson = call.Args.ValueKind == JsonValueKind.Undefined
            ? null
            : call.Args.GetRawText()
    };

    private static TaskChainStep ActionStep(ParsedCommand cmd) => new()
    {
        Title = ActionTitle(cmd),
        Agent = ActionAgent(cmd.Intent),
        Status = "pending",
        Intent = cmd.Intent,
        TransactionType = cmd.TransactionType,
        PaymentMethod = cmd.PaymentMethod,
        Payload = new PendingActionPayload
        {
            ContactName = cmd.ContactName,
            Amount = cmd.Amount,
            DueDate = cmd.DueDate,
            Notes = cmd.Notes,
            IsVip = cmd.IsVip,
            PhoneNumber = cmd.PhoneNumber,
            NewName = cmd.NewName,
            TransactionId = cmd.TransactionId,
            IsInstallment = cmd.IsInstallment,
            InstallmentsCount = cmd.InstallmentsCount,
            FirstInstallmentDate = cmd.FirstInstallmentDate,
            InstallmentFrequency = cmd.InstallmentFrequency,
            InstallmentPlanMode = cmd.InstallmentPlanMode,
            CustomInstallments = cmd.CustomInstallments
        }
    };

    private static ParsedCommand ToParsedCommand(TaskChainStep step) => new()
    {
        Intent = step.Intent,
        FollowUpType = FollowUpType.None,
        TransactionType = step.TransactionType,
        PaymentMethod = step.PaymentMethod,
        ContactName = step.Payload.ContactName,
        Amount = step.Payload.Amount,
        DueDate = step.Payload.DueDate,
        Notes = step.Payload.Notes,
        IsVip = step.Payload.IsVip,
        PhoneNumber = step.Payload.PhoneNumber,
        NewName = step.Payload.NewName,
        TransactionId = step.Payload.TransactionId,
        IsInstallment = step.Payload.IsInstallment,
        InstallmentsCount = step.Payload.InstallmentsCount,
        FirstInstallmentDate = step.Payload.FirstInstallmentDate,
        InstallmentFrequency = step.Payload.InstallmentFrequency,
        InstallmentPlanMode = step.Payload.InstallmentPlanMode,
        CustomInstallments = step.Payload.CustomInstallments,
        Confidence = 1.0
    };

    private static ToolCall ToToolCall(TaskChainStep step)
    {
        JsonElement args = default;
        if (!string.IsNullOrWhiteSpace(step.ToolArgsJson))
        {
            using var doc = JsonDocument.Parse(step.ToolArgsJson);
            args = doc.RootElement.Clone();
        }

        return new ToolCall { Name = step.ToolName ?? string.Empty, Args = args };
    }

    private static List<AssistantStepDto> ToStepDtos(TaskChain chain) =>
        chain.Steps
            .Select(s => new AssistantStepDto { Title = s.Title, Agent = s.Agent, Status = s.Status })
            .ToList();

    /// <summary>إرفاق التشيك ليست بأي رد أثناء ما السلسلة شغالة وتحديث حالة الخطوة الحالية.</summary>
    private static void AttachChainSteps(SessionState state, AssistantResponse response)
    {
        var chain = state.Chain;
        if (chain == null || response.Steps != null)
            return;

        if (chain.CurrentIndex < chain.Steps.Count)
        {
            var current = chain.Steps[chain.CurrentIndex];
            current.Status = response.Type switch
            {
                "confirmation" => "awaiting_confirmation",
                "question" or "clarification" => "collecting",
                "cancelled" => "cancelled",
                _ => current.Status
            };
        }

        response.Steps = ToStepDtos(chain);
    }

    private static void CancelChain(SessionState state)
    {
        if (state.Chain == null)
            return;

        foreach (var step in state.Chain.Steps.Where(s => s.Status is "pending" or "collecting" or "awaiting_confirmation"))
            step.Status = "cancelled";

        state.Chain = null;
    }

    private static string ActionAgent(AssistantIntent intent) => intent switch
    {
        AssistantIntent.RecordPayment or AssistantIntent.MarkInstallmentPaid or AssistantIntent.SendReminder
            or AssistantIntent.ListOverdueInstallments or AssistantIntent.ListDueToday => "collections",
        AssistantIntent.CreateContact or AssistantIntent.SetContactVip => "sales",
        AssistantIntent.UpdateContactPhone or AssistantIntent.UpdateContactName => "support",
        AssistantIntent.CreateTransaction or AssistantIntent.DeleteTransaction
            or AssistantIntent.TotalDebts or AssistantIntent.ContactBalance => "accountant",
        _ => "manager"
    };

    private static string ToolAgent(string toolName) => toolName switch
    {
        "list_installments" or "get_debts_overview" => "collections",
        "search_contacts" or "list_vip_contacts" or "get_contact_info" => "sales",
        "get_notifications" or "list_notifications" => "support",
        "get_statistics" or "search_transactions" or "get_transaction_details"
            or "get_installments_of_transaction" => "accountant",
        _ => "manager"
    };

    private static string ActionTitle(ParsedCommand cmd)
    {
        var name = string.IsNullOrWhiteSpace(cmd.ContactName) ? "" : $" {cmd.ContactName}";
        var amount = cmd.Amount.HasValue ? $" بـ {cmd.Amount.Value:N0} جنيه" : "";
        return cmd.Intent switch
        {
            AssistantIntent.CreateTransaction => cmd.TransactionType == TransactionType.Purchase
                ? $"تسجيل شراء من{name}{amount}"
                : $"تسجيل بيع لـ{name}{amount}",
            AssistantIntent.RecordPayment or AssistantIntent.MarkInstallmentPaid => $"تسجيل سداد من{name}{amount}",
            AssistantIntent.SendReminder => $"تذكير{name} بالقسط",
            AssistantIntent.CreateContact => $"إضافة عميل{name}",
            AssistantIntent.SetContactVip => $"تحديث تمييز{name}",
            AssistantIntent.UpdateContactPhone => $"تحديث رقم{name}",
            AssistantIntent.UpdateContactName => $"تغيير اسم{name}",
            AssistantIntent.DeleteTransaction => $"حذف عملية{name}{amount}",
            AssistantIntent.ContactBalance => $"حساب{name}",
            AssistantIntent.TotalDebts => "إجمالي الديون",
            AssistantIntent.ListOverdueInstallments => "الأقساط المتأخرة",
            AssistantIntent.ListDueToday => "أقساط النهارده",
            AssistantIntent.SalesToday or AssistantIntent.SalesRange => "المبيعات",
            _ => "تنفيذ طلبك"
        };
    }

    private static string ToolTitle(string toolName) => toolName switch
    {
        "get_statistics" => "مراجعة المبيعات والمشتريات",
        "get_debts_overview" => "مراجعة إجمالي الديون",
        "list_installments" => "مراجعة الأقساط",
        "get_contact_info" => "مراجعة حساب عميل",
        "list_vip_contacts" => "العملاء المميزين",
        "search_contacts" => "البحث عن عميل",
        "get_notifications" or "list_notifications" => "مراجعة الإشعارات",
        "get_transaction_details" or "search_transactions" => "مراجعة العمليات",
        "get_installments_of_transaction" => "جدول أقساط عملية",
        "get_voice_recordings_summary" or "list_voice_recordings" or "get_voice_recording_details"
            => "التسجيلات الصوتية",
        _ => "تنفيذ طلبك"
    };
}
