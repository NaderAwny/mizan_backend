namespace Mizan.Application.DTOs.Assistant;

public class AssistantResponse
{
    public Guid SessionId { get; set; }
    public bool SessionReset { get; set; }
    public string Type { get; set; } = "answer"; // answer | clarification | question | confirmation | success | cancelled | error
    public string Message { get; set; } = string.Empty;

    /// <summary>نسخة قصيرة قابلة للنطق (TTS) من نفس الرد. حقل إضافي اختياري: الموبايل القديم يتجاهله.</summary>
    public string? SpokenText { get; set; }
    public object? Data { get; set; }
    public List<string>? Options { get; set; }
    public PendingActionDto? PendingAction { get; set; }
}
