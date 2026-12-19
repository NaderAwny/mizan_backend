using Mizan.Core.Exceptions;

namespace Mizan.Core.Entities;

/// <summary>
/// توكن deep link لربط عميل بتيليجرام: صاحب المحل بيولّده من التطبيق،
/// والعميل يفتح https://t.me/&lt;bot&gt;?start=&lt;token&gt; ويدوس Start مرة واحدة.
/// التوكن نفسه مش بيتحفظ — بيتحفظ الـ SHA-256 hash بتاعه بس — وبيُستخدم
/// مرة واحدة قبل انتهاء صلاحيته. توليد توكن جديد لنفس العميل بيلغي اللي قبله.
/// </summary>
public class ContactTelegramLinkToken
{
    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public Guid ContactId { get; private set; }
    public string TokenHash { get; private set; } = string.Empty;
    public DateTime ExpiresAt { get; private set; }
    public DateTime? UsedAt { get; private set; }

    /// <summary>اتلغى قبل الاستخدام (اتولّد توكن أحدث لنفس العميل).</summary>
    public DateTime? RevokedAt { get; private set; }

    public DateTime CreatedAt { get; private set; }

    public User? Owner { get; private set; }
    public Contact? Contact { get; private set; }

    private ContactTelegramLinkToken() { } // Required for EF Core

    public static ContactTelegramLinkToken Create(
        Guid ownerUserId,
        Guid contactId,
        string tokenHash,
        DateTime expiresAtUtc)
    {
        if (ownerUserId == Guid.Empty)
            throw new DomainException("معرف المستخدم غير صالح");

        if (contactId == Guid.Empty)
            throw new DomainException("معرف العميل غير صالح");

        if (string.IsNullOrWhiteSpace(tokenHash))
            throw new DomainException("توكن الربط غير صالح");

        return new ContactTelegramLinkToken
        {
            Id = Guid.NewGuid(),
            OwnerUserId = ownerUserId,
            ContactId = contactId,
            TokenHash = tokenHash.Trim(),
            ExpiresAt = expiresAtUtc,
            UsedAt = null,
            RevokedAt = null,
            CreatedAt = DateTime.UtcNow
        };
    }

    public bool IsUsable(DateTime utcNow) =>
        UsedAt == null && RevokedAt == null && utcNow <= ExpiresAt;

    public void MarkUsed()
    {
        UsedAt = DateTime.UtcNow;
    }

    public void Revoke()
    {
        if (UsedAt == null && RevokedAt == null)
            RevokedAt = DateTime.UtcNow;
    }
}
