namespace Mizan.Application.DTOs.Reminders;

/// <summary>
/// إعدادات قنوات التذكير كما يراها الموبايل — حالات منطقية فقط،
/// من غير أي أسرار أو معرفات إعدادات WhatsApp API.
/// </summary>
public class ReminderSettingsResponse
{
    /// <summary>WhatsApp Cloud API مفعّل وإعداداته كاملة.</summary>
    public bool WhatsAppApiConfigured { get; set; }

    /// <summary>الإرسال التلقائي شغال فعلياً (حالياً = WhatsAppApiConfigured).</summary>
    public bool AutoSendEnabled { get; set; }

    /// <summary>الإرسال اليدوي المجاني (wa.me من موبايل صاحب المحل) متاح دائماً.</summary>
    public bool ManualSendEnabled { get; set; } = true;
}
