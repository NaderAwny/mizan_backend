namespace Mizan.Application.DTOs.Assistant;

public class PendingActionDto
{
    public Guid ActionId { get; set; }
    public string Intent { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }
    public string? ContactName { get; set; }
    public decimal? Amount { get; set; }
    public int? InstallmentNumber { get; set; }
    public DateTime? DueDate { get; set; }

    // Additional optional fields for rich UI / cards
    public string? PhoneNumber { get; set; }
    public bool? IsVip { get; set; }
    public string? PaymentMethod { get; set; }
    public bool? IsInstallment { get; set; }
    public int? InstallmentsCount { get; set; }
    public Guid? TransactionId { get; set; }
}
