namespace Mizan.Core.Entities;

/// <summary>
/// كيانات «شركة ميزان»: سجل نشاط/تدقيق، موافقات، وعود، كارت عميل، Telegram، اقتراحات.
/// قواعد ثابتة: لا فلوس تُسجَّل دون موافقة صاحب المحل، ولا إرسال دون موافقة العميل (consent).
/// </summary>
public class CompanyActivity
{
    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public string Type { get; private set; } = string.Empty;
    public string Title { get; private set; } = string.Empty;
    public string Message { get; private set; } = string.Empty;
    public Guid? ContactId { get; private set; }
    public Guid? InstallmentId { get; private set; }
    public decimal? Amount { get; private set; }
    public string? DedupeKey { get; private set; }
    public DateTime CreatedAt { get; private set; }

    public User? Owner { get; private set; }
    private CompanyActivity() { }

    public static CompanyActivity Create(Guid ownerUserId, string type, string title, string message,
        Guid? contactId = null, Guid? installmentId = null, decimal? amount = null, string? dedupeKey = null)
        => new()
        {
            Id = Guid.NewGuid(), OwnerUserId = ownerUserId, Type = type,
            Title = Trunc(title, 200), Message = Trunc(message, 1000),
            ContactId = contactId, InstallmentId = installmentId, Amount = amount,
            DedupeKey = dedupeKey == null ? null : Trunc(dedupeKey, 200),
            CreatedAt = DateTime.UtcNow
        };

    private static string Trunc(string s, int max) => s.Length <= max ? s : s[..max];
}

public class CompanyApproval
{
    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    /// <summary>payment_claim | transfer</summary>
    public string Type { get; private set; } = string.Empty;
    /// <summary>pending | approved | rejected</summary>
    public string Status { get; private set; } = "pending";
    public Guid? ContactId { get; private set; }
    public string ContactName { get; private set; } = string.Empty;
    public Guid? InstallmentId { get; private set; }
    public decimal Amount { get; private set; }
    public string? Channel { get; private set; }
    public string? SenderName { get; private set; }
    public string? Reference { get; private set; }
    public string? Note { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? DecidedAt { get; private set; }

    public User? Owner { get; private set; }
    private CompanyApproval() { }

    public static CompanyApproval Create(Guid ownerUserId, string type, decimal amount, string contactName,
        Guid? contactId = null, Guid? installmentId = null, string? channel = null,
        string? senderName = null, string? reference = null, string? note = null)
        => new()
        {
            Id = Guid.NewGuid(), OwnerUserId = ownerUserId, Type = type, Status = "pending",
            Amount = amount, ContactName = contactName.Length <= 200 ? contactName : contactName[..200],
            ContactId = contactId, InstallmentId = installmentId, Channel = channel,
            SenderName = senderName, Reference = reference,
            Note = note == null ? null : (note.Length <= 500 ? note : note[..500]),
            CreatedAt = DateTime.UtcNow
        };

    /// <summary>Idempotent: القرار الأول فقط يُحتسب؛ إعادة الضغط لا تغيّر شيئًا.</summary>
    public bool Decide(bool approve)
    {
        if (Status != "pending") return false;
        Status = approve ? "approved" : "rejected";
        DecidedAt = DateTime.UtcNow;
        return true;
    }
}

public class CustomerPromise
{
    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public Guid ContactId { get; private set; }
    public Guid? InstallmentId { get; private set; }
    public DateTime PromisedDate { get; private set; }
    /// <summary>active | kept | broken | cancelled</summary>
    public string Status { get; private set; } = "active";
    public string Source { get; private set; } = string.Empty;
    public string? Note { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    public User? Owner { get; private set; }
    private CustomerPromise() { }

    public static CustomerPromise Create(Guid ownerUserId, Guid contactId, Guid? installmentId,
        DateTime promisedDate, string source, string? note = null)
        => new()
        {
            Id = Guid.NewGuid(), OwnerUserId = ownerUserId, ContactId = contactId,
            InstallmentId = installmentId, PromisedDate = promisedDate.Date, Status = "active",
            Source = source, Note = note, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        };

    public void SetStatus(string status)
    {
        if (Status != "active") return;
        Status = status;
        UpdatedAt = DateTime.UtcNow;
    }
}

public class CustomerCardLink
{
    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public Guid ContactId { get; private set; }
    /// <summary>SHA-256 hex للتوكن؛ التوكن الخام لا يُحفظ أبدًا.</summary>
    public string TokenHash { get; private set; } = string.Empty;
    public DateTime ExpiresAt { get; private set; }
    public DateTime? RevokedAt { get; private set; }
    public DateTime? ConsentAt { get; private set; }
    public DateTime? OptedOutAt { get; private set; }
    public DateTime? LastUsedAt { get; private set; }
    public DateTime CreatedAt { get; private set; }

    public User? Owner { get; private set; }
    private CustomerCardLink() { }

    public static CustomerCardLink Create(Guid ownerUserId, Guid contactId, string tokenHash, DateTime expiresAt)
        => new()
        {
            Id = Guid.NewGuid(), OwnerUserId = ownerUserId, ContactId = contactId,
            TokenHash = tokenHash, ExpiresAt = expiresAt, CreatedAt = DateTime.UtcNow
        };

    public bool IsUsable(DateTime nowUtc) => RevokedAt == null && ExpiresAt > nowUtc;
    public bool CanReceive => ConsentAt != null && OptedOutAt == null && RevokedAt == null && ExpiresAt > DateTime.UtcNow;
    public void Touch() => LastUsedAt = DateTime.UtcNow;
    public void GiveConsent() { ConsentAt ??= DateTime.UtcNow; OptedOutAt = null; }
    public void OptOut() => OptedOutAt = DateTime.UtcNow;
    public void Revoke() => RevokedAt ??= DateTime.UtcNow;
}

public class CustomerCardPushSubscription
{
    public Guid Id { get; private set; }
    public Guid LinkId { get; private set; }
    public string Endpoint { get; private set; } = string.Empty;
    public string P256dh { get; private set; } = string.Empty;
    public string Auth { get; private set; } = string.Empty;
    public int FailureCount { get; private set; }
    public DateTime? LastSuccessAt { get; private set; }
    public DateTime CreatedAt { get; private set; }

    private CustomerCardPushSubscription() { }

    public static CustomerCardPushSubscription Create(Guid linkId, string endpoint, string p256dh, string auth)
        => new()
        {
            Id = Guid.NewGuid(), LinkId = linkId, Endpoint = endpoint,
            P256dh = p256dh, Auth = auth, CreatedAt = DateTime.UtcNow
        };

    public void MarkSuccess() { LastSuccessAt = DateTime.UtcNow; FailureCount = 0; }
    public void MarkFailure() => FailureCount++;
}

public class TelegramLink
{
    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    /// <summary>null = ربط صاحب المحل نفسه؛ غير ذلك عميل.</summary>
    public Guid? ContactId { get; private set; }
    public long? ChatId { get; private set; }
    public string? CodeHash { get; private set; }
    public DateTime? CodeExpiresAt { get; private set; }
    public DateTime? ConsentAt { get; private set; }
    public DateTime? OptedOutAt { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    public User? Owner { get; private set; }
    private TelegramLink() { }

    public static TelegramLink CreatePending(Guid ownerUserId, Guid? contactId, string codeHash, DateTime codeExpiresAt)
        => new()
        {
            Id = Guid.NewGuid(), OwnerUserId = ownerUserId, ContactId = contactId,
            CodeHash = codeHash, CodeExpiresAt = codeExpiresAt,
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        };

    public bool IsLinked => ChatId != null && ConsentAt != null && OptedOutAt == null;

    public void RefreshCode(string codeHash, DateTime codeExpiresAt)
    {
        CodeHash = codeHash; CodeExpiresAt = codeExpiresAt; UpdatedAt = DateTime.UtcNow;
    }

    public void LinkChat(long chatId)
    {
        ChatId = chatId; ConsentAt = DateTime.UtcNow; OptedOutAt = null;
        CodeHash = null; CodeExpiresAt = null; UpdatedAt = DateTime.UtcNow;
    }

    public void OptOut() { OptedOutAt = DateTime.UtcNow; UpdatedAt = DateTime.UtcNow; }
}

public class CompanySuggestionState
{
    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public string SuggestionKey { get; private set; } = string.Empty;
    /// <summary>dismissed | accepted</summary>
    public string Status { get; private set; } = string.Empty;
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    public User? Owner { get; private set; }
    private CompanySuggestionState() { }

    public static CompanySuggestionState Create(Guid ownerUserId, string key, string status)
        => new()
        {
            Id = Guid.NewGuid(), OwnerUserId = ownerUserId, SuggestionKey = key, Status = status,
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        };

    public void SetStatus(string status) { Status = status; UpdatedAt = DateTime.UtcNow; }
}
