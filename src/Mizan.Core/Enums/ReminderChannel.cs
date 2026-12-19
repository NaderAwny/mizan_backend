namespace Mizan.Core.Enums;

/// <summary>
/// قناة تذكير تحصيل للعميل. None معناها الإرسال اتمنع قبل اختيار قناة
/// (مثلاً مفيش رقم موبايل صحيح) واتسجل في سجل الإرسال بسبب المنع.
/// واتساب الرسمي/SMS/المكالمات مش قنوات دلوقتي — بعد أول دخل.
/// </summary>
public enum ReminderChannel
{
    None = 0,
    Telegram = 1,
    Email = 2
}
