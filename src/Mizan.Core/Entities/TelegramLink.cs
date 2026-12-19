using Mizan.Core.Exceptions;

namespace Mizan.Core.Entities;

/// <summary>ربط حساب صاحب المحل بمحادثة تيليجرام واحدة (chat_id).</summary>
public class TelegramLink
{
    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public long ChatId { get; private set; }
    public string? Username { get; private set; }
    public DateTime LinkedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    public User? Owner { get; private set; }

    private TelegramLink() { } // Required for EF Core

    public static TelegramLink Create(Guid ownerUserId, long chatId, string? username)
    {
        if (ownerUserId == Guid.Empty)
            throw new DomainException("معرف المستخدم غير صالح");

        if (chatId == 0)
            throw new DomainException("معرف محادثة تيليجرام غير صالح");

        var now = DateTime.UtcNow;
        return new TelegramLink
        {
            Id = Guid.NewGuid(),
            OwnerUserId = ownerUserId,
            ChatId = chatId,
            Username = string.IsNullOrWhiteSpace(username) ? null : username.Trim(),
            LinkedAt = now,
            UpdatedAt = now
        };
    }

    public void Relink(long chatId, string? username)
    {
        if (chatId == 0)
            throw new DomainException("معرف محادثة تيليجرام غير صالح");

        ChatId = chatId;
        Username = string.IsNullOrWhiteSpace(username) ? Username : username.Trim();
        UpdatedAt = DateTime.UtcNow;
    }
}
