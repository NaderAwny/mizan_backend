namespace Mizan.Application.DTOs.WhatsApp;

/// <summary>
/// إعدادات WhatsApp Cloud API الرسمي (Sprint 4).
/// قرار منتج: الحل المجاني اليدوي (wa.me من موبايل صاحب المحل) هو الأساس،
/// والإرسال التلقائي المدفوع مقفل افتراضياً ولا يعمل إلا بإعدادات كاملة
/// وموافقة صريحة (WhatsAppOptIn) لكل عميل.
/// الأسرار (AccessToken / AppSecret / VerifyToken) تأتي من متغيرات البيئة فقط:
/// WhatsAppApi__AccessToken / WhatsAppApi__AppSecret / WhatsAppApi__VerifyToken
/// ولا تُكتب أبداً في appsettings أو الكود.
/// </summary>
public class WhatsAppApiOptions
{
    public const string SectionName = "WhatsAppApi";

    /// <summary>مقفل افتراضياً. التفعيل قرار صريح بعد تجهيز رقم بيزنس وقالب معتمد.</summary>
    public bool Enabled { get; set; } = false;

    /// <summary>معرف رقم هاتف البيزنس في Meta (Phone Number ID).</summary>
    public string PhoneNumberId { get; set; } = string.Empty;

    /// <summary>توكن الوصول الدائم — من البيئة/الأسرار فقط.</summary>
    public string AccessToken { get; set; } = string.Empty;

    /// <summary>اسم قالب Utility المعتمد لتذكير القسط (متغيرات: الاسم، المبلغ، تاريخ الاستحقاق).</summary>
    public string TemplateName { get; set; } = string.Empty;

    public string TemplateLanguage { get; set; } = "ar_EG";

    /// <summary>توكن تحقق الـ Webhook (يُدخل في إعدادات Meta) — من البيئة/الأسرار فقط.</summary>
    public string VerifyToken { get; set; } = string.Empty;

    /// <summary>سر التطبيق للتحقق من توقيع Webhook — من البيئة/الأسرار فقط.</summary>
    public string AppSecret { get; set; } = string.Empty;

    /// <summary>سقف رسايل تلقائية يومي لكل مالك (بتوقيت مصر). صفر أو أقل = لا إرسال تلقائي.</summary>
    public int DailyMessageCapPerOwner { get; set; } = 50;

    /// <summary>فترة فحص خدمة الإرسال التلقائي بالدقائق.</summary>
    public int CheckIntervalMinutes { get; set; } = 60;

    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>هل الإعدادات كاملة بما يكفي للإرسال الفعلي؟</summary>
    public bool IsConfigured =>
        Enabled
        && !string.IsNullOrWhiteSpace(PhoneNumberId)
        && !string.IsNullOrWhiteSpace(AccessToken)
        && !string.IsNullOrWhiteSpace(TemplateName)
        && DailyMessageCapPerOwner > 0;
}
