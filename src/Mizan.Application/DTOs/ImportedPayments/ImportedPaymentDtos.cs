using System.ComponentModel.DataAnnotations;
using Mizan.Core.Enums;

namespace Mizan.Application.DTOs.ImportedPayments;

/// <summary>حدث دفع مستخرج على الجهاز من إشعار محفظة/بنك — النص الخام ما بيترفعش.</summary>
public class CreateImportedPaymentRequest
{
    [Required]
    public ImportedPaymentProvider Provider { get; set; }

    [Required]
    [Range(typeof(decimal), "0.01", "999999999", ErrorMessage = "Amount must be between 0.01 and 999,999,999")]
    public decimal Amount { get; set; }

    [Required]
    public ImportedPaymentDirection Direction { get; set; }

    [MaxLength(200, ErrorMessage = "اسم المرسل يجب ألا يتجاوز 200 حرف")]
    public string? SenderName { get; set; }

    [MaxLength(30, ErrorMessage = "رقم المرسل يجب ألا يتجاوز 30 حرف")]
    public string? SenderPhone { get; set; }

    [MaxLength(100, ErrorMessage = "الرقم المرجعي يجب ألا يتجاوز 100 حرف")]
    public string? ExternalReference { get; set; }

    [Required]
    public DateTime OccurredAt { get; set; }

    [Range(typeof(decimal), "0", "1", ErrorMessage = "Confidence must be between 0 and 1")]
    public decimal? Confidence { get; set; }
}

public class ConfirmImportedPaymentRequest
{
    public Guid? ContactId { get; set; }
    public Guid? InstallmentId { get; set; }
}

public class ImportedPaymentItemResponse
{
    public Guid Id { get; set; }
    public ImportedPaymentProvider Provider { get; set; }
    public decimal Amount { get; set; }
    public ImportedPaymentDirection Direction { get; set; }
    public string? SenderName { get; set; }
    public string? SenderPhone { get; set; }
    public string? ExternalReference { get; set; }
    public DateTime OccurredAt { get; set; }
    public ImportedPaymentStatus Status { get; set; }
    public decimal? Confidence { get; set; }
    public Guid? SuggestedContactId { get; set; }
    public string? SuggestedContactName { get; set; }
    public Guid? SuggestedInstallmentId { get; set; }
    public string? SuggestionReason { get; set; }
}

public class ImportedPaymentListResponse
{
    public List<ImportedPaymentItemResponse> Items { get; set; } = new();
    public int TotalCount { get; set; }
}

public class ImportedPaymentActionResponse
{
    public Guid Id { get; set; }
    public ImportedPaymentStatus Status { get; set; }
    public Guid? TransactionId { get; set; }
}
