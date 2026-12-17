using Mizan.Core.Entities;
using Mizan.Core.Enums;

namespace Mizan.Application.DTOs.Assistant;

public class ParsedCommand
{
    public AssistantIntent Intent { get; set; } = AssistantIntent.Unknown;
    public FollowUpType FollowUpType { get; set; } = FollowUpType.None;
    public TransactionType? TransactionType { get; set; }
    public PaymentMethod? PaymentMethod { get; set; }
    public string? ContactName { get; set; }
    public decimal? Amount { get; set; }
    public DateTime? DueDate { get; set; }
    public string? Notes { get; set; }
    public int? SelectedOptionIndex { get; set; }
    public double Confidence { get; set; } = 1.0;

    // Full access fields
    public bool? IsVip { get; set; }
    public string? PhoneNumber { get; set; }
    public string? NewName { get; set; }
    public Guid? TransactionId { get; set; }
    public Guid? InstallmentId { get; set; }
    public bool? IsInstallment { get; set; }
    public int? InstallmentsCount { get; set; }
    public DateTime? FirstInstallmentDate { get; set; }
    public InstallmentFrequency? InstallmentFrequency { get; set; }
    public InstallmentPlanMode? InstallmentPlanMode { get; set; }
    public List<CustomInstallmentDraft>? CustomInstallments { get; set; }
}
