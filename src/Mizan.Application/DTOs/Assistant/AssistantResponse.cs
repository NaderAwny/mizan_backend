namespace Mizan.Application.DTOs.Assistant;

public class AssistantResponse
{
    public Guid SessionId { get; set; }
    public bool SessionReset { get; set; }
    public string Type { get; set; } = "answer"; // answer | clarification | question | confirmation | success | cancelled | error
    public string Message { get; set; } = string.Empty;
    public object? Data { get; set; }
    public List<string>? Options { get; set; }
    public PendingActionDto? PendingAction { get; set; }

    // ── يا ميزان متعدد الطلبات (اختيارية، لا تكسر العملاء الحاليين) ──
    public List<AssistantStepDto>? Steps { get; set; }
    public string? PendingQuestion { get; set; }
    public bool NeedsConfirmation { get; set; }
}

public class AssistantStepDto
{
    public string Title { get; set; } = string.Empty;
    /// <summary>pending | waiting | done | failed</summary>
    public string Status { get; set; } = "pending";
    public string? Result { get; set; }
}
