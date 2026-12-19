using Mizan.Core.Enums;
using Mizan.Core.Exceptions;

namespace Mizan.Core.Entities;

/// <summary>
/// إعدادات فريق الوكلاء لصاحب محل واحد: الوضع (مساعد/طيار آلي) وحدود التصرف
/// اللي صاحب المحل حاططها (أقصى تأجيل، أقصى خصم، قائمة منع التواصل).
/// الافتراضي دائماً وضع المساعد: مفيش إجراء مالي من غير تأكيده.
/// </summary>
public class AgentSettings
{
    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public AgentMode Mode { get; private set; } = AgentMode.Assistant;
    public int MaxPostponeDays { get; private set; }
    public decimal MaxDiscountPercent { get; private set; }
    public string DoNotContactJson { get; private set; } = "[]";
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    public User? Owner { get; private set; }

    private AgentSettings() { } // Required for EF Core

    public static AgentSettings CreateDefault(Guid ownerUserId)
    {
        if (ownerUserId == Guid.Empty)
            throw new DomainException("معرف المستخدم غير صالح");

        var now = DateTime.UtcNow;
        return new AgentSettings
        {
            Id = Guid.NewGuid(),
            OwnerUserId = ownerUserId,
            Mode = AgentMode.Assistant,
            MaxPostponeDays = 0,
            MaxDiscountPercent = 0m,
            DoNotContactJson = "[]",
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public void Update(AgentMode mode, int maxPostponeDays, decimal maxDiscountPercent, string doNotContactJson)
    {
        if (maxPostponeDays < 0 || maxPostponeDays > 365)
            throw new DomainException("أقصى تأجيل لازم يكون بين 0 و365 يوم");

        if (maxDiscountPercent < 0m || maxDiscountPercent > 100m)
            throw new DomainException("أقصى خصم لازم يكون بين 0 و100٪");

        Mode = mode;
        MaxPostponeDays = maxPostponeDays;
        MaxDiscountPercent = maxDiscountPercent;
        DoNotContactJson = string.IsNullOrWhiteSpace(doNotContactJson) ? "[]" : doNotContactJson.Trim();
        UpdatedAt = DateTime.UtcNow;
    }
}
