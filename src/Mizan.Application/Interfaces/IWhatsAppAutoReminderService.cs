namespace Mizan.Application.Interfaces;

public interface IWhatsAppAutoReminderService
{
    /// <summary>
    /// يولّد ويرسل تذكيرات WhatsApp API التلقائية لعملاء WhatsAppOptIn فقط،
    /// بسقف يومي لكل مالك، ويقف عند الدفع/الرد/إلغاء الموافقة.
    /// لو الخدمة مقفلة أو الإعداد ناقص يرجع صفر من غير أي إرسال أو توليد.
    /// يرجع عدد الرسايل المرسلة فعلاً.
    /// </summary>
    Task<int> SendDueRemindersAsync(CancellationToken cancellationToken = default);
}
