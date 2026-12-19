using Mizan.Application.DTOs.Team;

namespace Mizan.Application.Interfaces;

/// <summary>
/// قناة تذكير عملاء وكيل التحصيل: تيليجرام (بربط وموافقة صريحة من العميل نفسه)
/// وإيميل كقناة موازية. تحقق صارم قبل أي إرسال: رقم مصري صحيح على العميل
/// دايماً، ولتيليجرام ربط + موافقة فعالة. اللي مش حاطط رقم ما يتبعتلوش أبداً.
/// واتساب الرسمي/SMS/المكالمات مش دلوقتي — بعد أول دخل.
/// </summary>
public interface ICustomerReminderService
{
    /// <summary>بادئة توكن ربط العميل في /start — بتميزه عن كود ربط صاحب المحل.</summary>
    const string CustomerTokenPrefix = "c_";

    /// <summary>توليد لينك/QR ربط لعميل (محمي بـ JWT عند الكنترولر). بيلغي أي توكن قبله.</summary>
    Task<CustomerTelegramLinkResponse> CreateCustomerLinkAsync(
        Guid userId, Guid contactId, CancellationToken cancellationToken = default);

    Task<CustomerChannelStatusResponse> GetCustomerChannelStatusAsync(
        Guid userId, Guid contactId, CancellationToken cancellationToken = default);

    /// <summary>إلغاء ربط/موافقة العميل من صاحب المحل — بيوقف كل التذكيرات لحد ربط جديد.</summary>
    Task<CustomerChannelStatusResponse> RevokeCustomerLinkAsync(
        Guid userId, Guid contactId, CancellationToken cancellationToken = default);

    /// <summary>معاينة من غير إرسال ومن غير سجل: التحققات، القناة المفضلة، ونص الرسالة.</summary>
    Task<ReminderDispatchResponse> PreviewReminderAsync(
        Guid userId, Guid contactId, ReminderDispatchRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// إرسال فعلي مع سجل لكل محاولة. وضع المساعد محتاج Confirmed=true،
    /// والطيار الآلي بيبعت ضمن حدوده (منع تواصل/موافقة/تصعيد/مرة في اليوم).
    /// </summary>
    Task<ReminderDispatchResponse> SendReminderAsync(
        Guid userId, Guid contactId, SendReminderRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CollectionReminderLogDto>> GetReminderLogsAsync(
        Guid userId, Guid contactId, int take = 20, CancellationToken cancellationToken = default);

    /// <summary>
    /// معالجة /start &lt;customer-token&gt; من الـ webhook: ربط chat_id بالعميل
    /// وتسجيل موافقته. بيرجع أكشن الـ webhook (customer_linked / customer_link_invalid / ...).
    /// </summary>
    Task<string> HandleCustomerStartAsync(
        long chatId, string? username, string token, CancellationToken cancellationToken = default);

    /// <summary>
    /// معالجة STOP من الـ webhook: إلغاء موافقة المحادثة دي عند كل المحلات.
    /// بيرجع true لو المحادثة مربوطة كعميل أصلاً (واتعامل معاها ورد عليها).
    /// </summary>
    Task<bool> HandleStopAsync(long chatId, CancellationToken cancellationToken = default);

    /// <summary>المحادثة دي مربوطة كعميل بموافقة فعالة؟ (عشان ردود البوت ما تخلطش بين عميل وصاحب محل)</summary>
    Task<bool> HasActiveCustomerLinkAsync(long chatId, CancellationToken cancellationToken = default);
}
