using Mizan.Core.Enums;
using Mizan.Core.Exceptions;

namespace Mizan.Core.Entities;

/// <summary>
/// سجل تدقيق واستخدام ليا ميزان (Sprint 2):
/// - Command: كل أمر وارد مقبول/مرفوض بسبب سقف الاستخدام، من غير حفظ نص الأمر.
/// - ActionExecuted: كل فعل اتنفّذ بعد تأكيد، بملخص آمن من غير أسماء أو أرقام هواتف.
/// </summary>
public class AssistantActionLog
{
    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public Guid? SessionId { get; private set; }
    public Guid? ActionId { get; private set; }
    public AssistantLogEventType EventType { get; private set; }
    public string? Intent { get; private set; }
    public string? Summary { get; private set; }
    public string? ConfirmationMethod { get; private set; }
    public AssistantLogResult Result { get; private set; }
    public DateTime CreatedAt { get; private set; }

    // Navigation properties
    public User? Owner { get; private set; }

    private AssistantActionLog() { } // Required for EF Core

    public static AssistantActionLog CreateCommand(
        Guid ownerUserId,
        Guid? sessionId,
        AssistantLogResult result)
    {
        if (result != AssistantLogResult.Accepted && result != AssistantLogResult.RateLimited)
            throw new DomainException("نتيجة أمر المساعد غير صالحة");

        return Create(ownerUserId, sessionId, null, AssistantLogEventType.Command,
            intent: null, summary: null, confirmationMethod: null, result);
    }

    public static AssistantActionLog CreateExecutedAction(
        Guid ownerUserId,
        Guid sessionId,
        Guid actionId,
        string intent,
        string summary,
        string confirmationMethod)
    {
        if (sessionId == Guid.Empty)
            throw new DomainException("معرف جلسة المساعد غير صالح");

        if (actionId == Guid.Empty)
            throw new DomainException("معرف فعل المساعد غير صالح");

        return Create(ownerUserId, sessionId, actionId, AssistantLogEventType.ActionExecuted,
            intent, summary, confirmationMethod, AssistantLogResult.Succeeded);
    }

    private static AssistantActionLog Create(
        Guid ownerUserId,
        Guid? sessionId,
        Guid? actionId,
        AssistantLogEventType eventType,
        string? intent,
        string? summary,
        string? confirmationMethod,
        AssistantLogResult result)
    {
        if (ownerUserId == Guid.Empty)
            throw new DomainException("معرف المستخدم غير صالح");

        return new AssistantActionLog
        {
            Id = Guid.NewGuid(),
            OwnerUserId = ownerUserId,
            SessionId = sessionId,
            ActionId = actionId,
            EventType = eventType,
            Intent = TrimOrNull(intent, 100, "نية فعل المساعد تتجاوز الحد المسموح"),
            Summary = TrimOrNull(summary, 500, "ملخص فعل المساعد يتجاوز الحد المسموح"),
            ConfirmationMethod = TrimOrNull(confirmationMethod, 50, "طريقة تأكيد فعل المساعد تتجاوز الحد المسموح"),
            Result = result,
            CreatedAt = DateTime.UtcNow
        };
    }

    private static string? TrimOrNull(string? value, int maxLength, string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
            throw new DomainException(errorMessage);

        return trimmed;
    }
}
