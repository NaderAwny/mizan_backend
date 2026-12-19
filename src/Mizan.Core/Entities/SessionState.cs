using Mizan.Core.Enums;

namespace Mizan.Core.Entities;

public class SessionState
{
    public PendingAction? PendingAction { get; set; }
    public PendingChoice? PendingChoice { get; set; }
    public LastResultRefs? LastResultRefs { get; set; }
    public LastQueryInfo? LastQuery { get; set; }
    public AssistantMultiPlan? MultiPlan { get; set; }
}

/// <summary>خطة متعددة الخطوات محفوظة في الجلسة لتكمل بعد سؤال عن الناقص أو تأكيد.</summary>
public class AssistantMultiPlan
{
    public List<AssistantMultiStep> Steps { get; set; } = new();
    public string? PendingQuestion { get; set; }
    public string? AwaitingField { get; set; }
    public bool AwaitingConfirmation { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class AssistantMultiStep
{
    public string Kind { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Status { get; set; } = "pending";
    public string? ContactName { get; set; }
    public Guid? ContactId { get; set; }
    public string? PhoneNumber { get; set; }
    public string? Email { get; set; }
    public decimal? Amount { get; set; }
    public int? InstallmentsCount { get; set; }
    public string? Result { get; set; }
}

public class PendingAction
{
    public Guid ActionId { get; set; } = Guid.NewGuid();
    public AssistantIntent Intent { get; set; }
    public TransactionType? TransactionType { get; set; }
    public PaymentMethod? PaymentMethod { get; set; }
    public PendingActionPayload Payload { get; set; } = new();
    public List<string> MissingFields { get; set; } = new();
    public PendingActionStatus Status { get; set; } = PendingActionStatus.Collecting;
    public DateTime ExpiresAt { get; set; }
    public bool Executed { get; set; }
    public DateTime? ExecutedAt { get; set; }
    public string? ExecutionResultJson { get; set; }

    public bool IsExpired(DateTime utcNow) => utcNow > ExpiresAt;

    public bool IsExecutionResultRetained(DateTime utcNow, int retentionMinutes = 10) =>
        Executed && ExecutedAt.HasValue && utcNow <= ExecutedAt.Value.AddMinutes(retentionMinutes);
}

public class PendingActionPayload
{
    public Guid? ContactId { get; set; }
    public string? ContactName { get; set; }
    public decimal? Amount { get; set; }
    public DateTime? DueDate { get; set; }
    public string? Notes { get; set; }
    public Guid? InstallmentId { get; set; }
    public int? InstallmentNumber { get; set; }
    public TransactionType? OperationType { get; set; }
    public PaymentMethod? PaymentMethod { get; set; }
    public List<Guid>? TargetContactIds { get; set; }
    public List<string>? TargetContactNames { get; set; }
    public bool? IsVip { get; set; }
    public string? PhoneNumber { get; set; }
    public string? NewName { get; set; }
    public Guid? TransactionId { get; set; }
    public bool? IsInstallment { get; set; }
    public InstallmentPlanMode? InstallmentPlanMode { get; set; }
    public int? InstallmentsCount { get; set; }
    public DateTime? FirstInstallmentDate { get; set; }
    public InstallmentFrequency? InstallmentFrequency { get; set; }
    public List<CustomInstallmentDraft>? CustomInstallments { get; set; }
}

public class CustomInstallmentDraft
{
    public DateTime DueDate { get; set; }
    public decimal Amount { get; set; }
}

public class PendingChoice
{
    public string Prompt { get; set; } = string.Empty;
    public AssistantIntent Intent { get; set; }
    public List<ChoiceOption> Options { get; set; } = new();
}

public class ChoiceOption
{
    public int Index { get; set; }
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
}

public class LastResultRefs
{
    public string Category { get; set; } = string.Empty;
    public List<ResultRefItem> Items { get; set; } = new();
}

public class ResultRefItem
{
    public Guid Id { get; set; }
    public Guid? ContactId { get; set; }
    public string ContactName { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public DateTime? DueDate { get; set; }
    public int? InstallmentNumber { get; set; }
}

public class LastQueryInfo
{
    public AssistantIntent Intent { get; set; }
    public Guid? ContactId { get; set; }
    public string? ContactName { get; set; }
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
}

public class ChatMessageDto
{
    public string Role { get; set; } = "user"; // "user" | "assistant"
    public string Text { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}
