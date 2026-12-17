namespace Mizan.Application.DTOs.Assistant;

public class AssistantContext
{
    public DateTime CurrentDateTime { get; set; }
    public List<ContactLookupDto> Contacts { get; set; } = new();
    public string? PendingActionSummary { get; set; }
    public List<string>? AvailableOptions { get; set; }
    public string? LastQuerySummary { get; set; }
}

public class ContactLookupDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
}
