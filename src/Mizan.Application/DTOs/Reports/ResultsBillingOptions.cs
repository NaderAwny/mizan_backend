namespace Mizan.Application.DTOs.Reports;

/// <summary>
/// حساب رسم نتيجة RaaS المقترح في التقرير الشهري (رقم فقط، من غير تحصيل فعلي).
/// النسبة صفر افتراضياً حتى يقرر صاحب المنتج التسعير صراحة في الإعدادات.
/// </summary>
public class ResultsBillingOptions
{
    public const string SectionName = "ResultsBilling";

    /// <summary>نسبة الرسم من المتحصل بعد تذكير (مثال: 3 تعني 3%). صفر = لا رسم مقترح.</summary>
    public decimal FeePercent { get; set; } = 0m;

    /// <summary>سقف شهري للرسم المقترح بالجنيه. صفر أو أقل = من غير سقف.</summary>
    public decimal FeeCapMonthly { get; set; } = 0m;
}
