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
}
