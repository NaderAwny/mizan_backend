namespace Mizan.Core.Enums;

/// <summary>نتيجة محاولة إرسال تذكير تحصيل واحدة (بتتسجل في سجل الإرسال).</summary>
public enum ReminderSendStatus
{
    Sent = 0,
    Failed = 1,
    Blocked = 2
}
