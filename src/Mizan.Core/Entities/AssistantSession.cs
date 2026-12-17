using System.Text.Json;
using Mizan.Core.Exceptions;

namespace Mizan.Core.Entities;

public class AssistantSession
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public string MessagesJson { get; private set; } = "[]";
    public string StateJson { get; private set; } = "{}";
    public DateTime CreatedAt { get; private set; }
    public DateTime LastActivityAt { get; private set; }
    public DateTime ExpiresAt { get; private set; }
    public byte[] RowVersion { get; private set; } = Array.Empty<byte>();

    // Navigation property
    public User? User { get; private set; }

    private AssistantSession() { } // Required for EF Core

    public static AssistantSession Create(Guid userId, int idleMinutes = 15)
    {
        if (userId == Guid.Empty)
            throw new DomainException("معرف المستخدم غير صالح");

        var now = DateTime.UtcNow;
        return new AssistantSession
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            MessagesJson = "[]",
            StateJson = "{}",
            CreatedAt = now,
            LastActivityAt = now,
            ExpiresAt = now.AddMinutes(idleMinutes > 0 ? idleMinutes : 15)
        };
    }

    public void Touch(int idleMinutes = 15)
    {
        var now = DateTime.UtcNow;
        LastActivityAt = now;
        ExpiresAt = now.AddMinutes(idleMinutes > 0 ? idleMinutes : 15);
    }

    public void ExpireImmediately()
    {
        ExpiresAt = DateTime.UtcNow.AddSeconds(-1);
    }

    public void SetExpiresAt(DateTime expiresAt)
    {
        ExpiresAt = expiresAt;
    }

    public bool IsExpired(DateTime? utcNow = null)
    {
        var now = utcNow ?? DateTime.UtcNow;
        return now > ExpiresAt;
    }

    public List<ChatMessageDto> GetMessages()
    {
        if (string.IsNullOrWhiteSpace(MessagesJson))
            return new List<ChatMessageDto>();

        try
        {
            return JsonSerializer.Deserialize<List<ChatMessageDto>>(MessagesJson, JsonOptions)
                   ?? new List<ChatMessageDto>();
        }
        catch
        {
            return new List<ChatMessageDto>();
        }
    }

    public void AppendMessage(string role, string text, int maxMessages = 6)
    {
        var messages = GetMessages();
        messages.Add(new ChatMessageDto
        {
            Role = role,
            Text = text,
            Timestamp = DateTime.UtcNow
        });

        // Retain only the latest maxMessages
        if (messages.Count > maxMessages)
        {
            messages = messages.Skip(messages.Count - maxMessages).ToList();
        }

        MessagesJson = JsonSerializer.Serialize(messages, JsonOptions);
    }

    public SessionState GetState()
    {
        if (string.IsNullOrWhiteSpace(StateJson) || StateJson == "{}")
            return new SessionState();

        try
        {
            return JsonSerializer.Deserialize<SessionState>(StateJson, JsonOptions)
                   ?? new SessionState();
        }
        catch
        {
            return new SessionState();
        }
    }

    public void SetState(SessionState state)
    {
        StateJson = JsonSerializer.Serialize(state ?? new SessionState(), JsonOptions);
    }
}
