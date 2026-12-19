namespace Mizan.Application.DTOs.Assistant;

/// <summary>خطوة في تشيك ليست سلسلة المهام اللي بيعرضها المدير على الموبايل.</summary>
public class AssistantStepDto
{
    public string Title { get; set; } = string.Empty;

    /// <summary>manager | collections | sales | support | accountant</summary>
    public string Agent { get; set; } = "manager";

    /// <summary>pending | collecting | awaiting_confirmation | done | cancelled | failed | skipped</summary>
    public string Status { get; set; } = "pending";
}
