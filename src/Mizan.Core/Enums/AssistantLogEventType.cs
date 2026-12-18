namespace Mizan.Core.Enums;

/// <summary>
/// نوع حدث سجل المساعد: أمر وارد (لعدّ الاستخدام اليومي)
/// أو فعل منفّذ بعد تأكيد (Audit).
/// </summary>
public enum AssistantLogEventType
{
    Command = 0,
    ActionExecuted = 1
}
