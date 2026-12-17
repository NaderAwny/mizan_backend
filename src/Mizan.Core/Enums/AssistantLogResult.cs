namespace Mizan.Core.Enums;

/// <summary>
/// نتيجة حدث سجل المساعد.
/// الأوامر المقبولة فقط هي التي تُحسب ضمن سقف الاستخدام اليومي.
/// </summary>
public enum AssistantLogResult
{
    Accepted = 0,
    RateLimited = 1,
    Succeeded = 2
}
