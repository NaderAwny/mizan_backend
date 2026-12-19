using Mizan.Core.Exceptions;

namespace Mizan.Core.Entities;

/// <summary>
/// كود ربط مؤقت لتيليجرام. الكود نفسه مش بيتحفظ — بيتحفظ الـ hash بس،
/// وبيُستخدم مرة واحدة قبل انتهاء صلاحيته.
/// </summary>
public class TelegramLinkCode
{
    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public string CodeHash { get; private set; } = string.Empty;
    public DateTime ExpiresAt { get; private set; }
    public DateTime? UsedAt { get; private set; }
    public DateTime CreatedAt { get; private set; }

    public User? Owner { get; private set; }

    private TelegramLinkCode() { } // Required for EF Core

    public static TelegramLinkCode Create(Guid ownerUserId, string codeHash, int validMinutes)
    {
        if (ownerUserId == Guid.Empty)
            throw new DomainException("معرف المستخدم غير صالح");

        if (string.IsNullOrWhiteSpace(codeHash))
            throw new DomainException("كود الربط غير صالح");

        var now = DateTime.UtcNow;
        return new TelegramLinkCode
        {
            Id = Guid.NewGuid(),
            OwnerUserId = ownerUserId,
            CodeHash = codeHash.Trim(),
            ExpiresAt = now.AddMinutes(validMinutes > 0 ? validMinutes : 10),
            UsedAt = null,
            CreatedAt = now
        };
    }

    public bool IsUsable(DateTime utcNow) => UsedAt == null && utcNow <= ExpiresAt;

    public void MarkUsed()
    {
        UsedAt = DateTime.UtcNow;
    }
}
