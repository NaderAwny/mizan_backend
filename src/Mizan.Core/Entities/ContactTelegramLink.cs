using Mizan.Core.Exceptions;

namespace Mizan.Core.Entities;

/// <summary>
/// ربط عميل (Contact) عند صاحب محل بمحادثة تيليجرام (chat_id) مع موافقة صريحة.
/// البوت ما يقدرش يبعت برقم التليفون لوحده: الصف ده ما بيتخلقش غير لما العميل
/// نفسه يفتح لينك/QR البوت ويدوس Start بالتوكن المربوط بيه — وساعتها بس
/// بتتسجل الموافقة وتاريخها. STOP من العميل (أو إلغاء صاحب المحل) بيلغي
/// الموافقة وبيوقف أي تذكير لحد ما يربط من جديد بلينك جديد.
/// </summary>
public class ContactTelegramLink
{
    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public Guid ContactId { get; private set; }
    public long ChatId { get; private set; }
    public string? Username { get; private set; }

    /// <summary>وقت الموافقة الصريحة (ضغطة Start بالتوكن). null = مفيش موافقة فعالة أبداً/لسه.</summary>
    public DateTime? ConsentGrantedAt { get; private set; }

    /// <summary>وقت إلغاء الموافقة (STOP من العميل أو إلغاء صاحب المحل)، وnull لو فعالة.</summary>
    public DateTime? ConsentRevokedAt { get; private set; }

    /// <summary>stop (العميل) | owner (صاحب المحل) — سبب آخر إلغاء، للتدقيق.</summary>
    public string? ConsentRevokedReason { get; private set; }

    public DateTime LinkedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    public User? Owner { get; private set; }
    public Contact? Contact { get; private set; }

    private ContactTelegramLink() { } // Required for EF Core

    /// <summary>الموافقة فعالة بس لو اتسجلت وماتلغتش بعدها.</summary>
    public bool IsConsentActive => ConsentGrantedAt != null && ConsentRevokedAt == null;

    public static ContactTelegramLink Create(
        Guid ownerUserId,
        Guid contactId,
        long chatId,
        string? username)
    {
        if (ownerUserId == Guid.Empty)
            throw new DomainException("معرف المستخدم غير صالح");

        if (contactId == Guid.Empty)
            throw new DomainException("معرف العميل غير صالح");

        if (chatId == 0)
            throw new DomainException("معرف محادثة تيليجرام غير صالح");

        var now = DateTime.UtcNow;
        return new ContactTelegramLink
        {
            Id = Guid.NewGuid(),
            OwnerUserId = ownerUserId,
            ContactId = contactId,
            ChatId = chatId,
            Username = string.IsNullOrWhiteSpace(username) ? null : username.Trim(),
            ConsentGrantedAt = now,
            ConsentRevokedAt = null,
            ConsentRevokedReason = null,
            LinkedAt = now,
            UpdatedAt = now
        };
    }

    /// <summary>
    /// إعادة ربط/تجديد موافقة: العميل فتح لينك جديد وداس Start (ممكن من محادثة تانية).
    /// بيسجل موافقة جديدة بتاريخها وبيمسح الإلغاء القديم.
    /// </summary>
    public void GrantConsent(long chatId, string? username)
    {
        if (chatId == 0)
            throw new DomainException("معرف محادثة تيليجرام غير صالح");

        var now = DateTime.UtcNow;
        ChatId = chatId;
        Username = string.IsNullOrWhiteSpace(username) ? Username : username.Trim();
        ConsentGrantedAt = now;
        ConsentRevokedAt = null;
        ConsentRevokedReason = null;
        LinkedAt = now;
        UpdatedAt = now;
    }

    /// <summary>إلغاء الموافقة فوراً. بيرجع true لو كانت فعالة واتلغت دلوقتي.</summary>
    public bool RevokeConsent(string reason)
    {
        if (!IsConsentActive)
            return false;

        var now = DateTime.UtcNow;
        ConsentRevokedAt = now;
        ConsentRevokedReason = string.IsNullOrWhiteSpace(reason) ? "stop" : reason.Trim();
        UpdatedAt = now;
        return true;
    }
}
