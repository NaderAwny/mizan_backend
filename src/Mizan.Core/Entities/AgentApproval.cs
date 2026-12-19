using Mizan.Core.Enums;
using Mizan.Core.Exceptions;

namespace Mizan.Core.Entities;

/// <summary>
/// طلب موافقة من فريق الوكلاء لصاحب المحل (مثال: زرار موافقة/رفض في تيليجرام).
/// القرار بيتسجل هنا؛ تنفيذ الإجراء نفسه بيتم في مرحلة لاحقة حسب نوعه.
/// </summary>
public class AgentApproval
{
    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public string Source { get; private set; } = "telegram";
    public string Summary { get; private set; } = string.Empty;
    public string? PayloadJson { get; private set; }
    public AgentApprovalStatus Status { get; private set; } = AgentApprovalStatus.Pending;
    public long? DecidedByChatId { get; private set; }
    public DateTime? DecidedAt { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    public User? Owner { get; private set; }

    private AgentApproval() { } // Required for EF Core

    public static AgentApproval Create(Guid ownerUserId, string source, string summary, string? payloadJson)
    {
        if (ownerUserId == Guid.Empty)
            throw new DomainException("معرف المستخدم غير صالح");

        if (string.IsNullOrWhiteSpace(summary))
            throw new DomainException("ملخص طلب الموافقة مطلوب");

        var now = DateTime.UtcNow;
        return new AgentApproval
        {
            Id = Guid.NewGuid(),
            OwnerUserId = ownerUserId,
            Source = string.IsNullOrWhiteSpace(source) ? "telegram" : source.Trim(),
            Summary = summary.Trim(),
            PayloadJson = string.IsNullOrWhiteSpace(payloadJson) ? null : payloadJson.Trim(),
            Status = AgentApprovalStatus.Pending,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    /// <summary>تسجيل القرار مرة واحدة بس؛ لو اتقرر قبل كده بيرجع false.</summary>
    public bool Decide(bool approved, long? decidedByChatId)
    {
        if (Status != AgentApprovalStatus.Pending)
            return false;

        Status = approved ? AgentApprovalStatus.Approved : AgentApprovalStatus.Rejected;
        DecidedByChatId = decidedByChatId;
        DecidedAt = DateTime.UtcNow;
        UpdatedAt = DateTime.UtcNow;
        return true;
    }
}
