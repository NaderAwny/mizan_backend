namespace Mizan.Application.DTOs.Reminders;

/// <summary>
/// تقرير نتيجة شهري قابل للفوترة: تذكيرات، متحصل بعد تذكير،
/// نسبة متأخرات أول/آخر الشهر بقدر ما تسمح به البيانات، ورسم مقترح كرقم فقط.
/// ملحوظة: نسخة PDF مؤجلة عمداً — ReportPdfGenerator الحالي مربوط بنموذج
/// التقارير الدورية ومُعلَّم obsolete، وإضافة نموذج جديد له تحتاج مراجعة عربية/اتجاه.
/// </summary>
public class MonthlyResultsReportResponse
{
    public int Year { get; set; }
    public int Month { get; set; }
    public DateTime FromUtc { get; set; }
    public DateTime ToUtcExclusive { get; set; }

    public int RemindersSent { get; set; }
    public int InstallmentsPaidAfterReminder { get; set; }
    public decimal CollectedAfterReminder { get; set; }

    /// <summary>متأخرات نهاية الشهر (أو الآن لو الشهر الحالي) — الاسم المباشر اللي بيقرأه الموبايل.</summary>
    public int OverdueCount { get; set; }
    public decimal OverdueAmount { get; set; }

    /// <summary>أقساط كانت مستحقة ومتأخرة عند بداية الشهر / إجمالي المستحق قبل بداية الشهر.</summary>
    public int OverdueCountAtMonthStart { get; set; }
    public decimal OverdueAmountAtMonthStart { get; set; }
    public decimal OverdueRatioAtMonthStart { get; set; }

    /// <summary>أقساط مستحقة ومتأخرة عند نهاية الشهر (أو الآن لو الشهر الحالي) / إجمالي المستحق قبلها.</summary>
    public int OverdueCountAtMonthEnd { get; set; }
    public decimal OverdueAmountAtMonthEnd { get; set; }
    public decimal OverdueRatioAtMonthEnd { get; set; }

    /// <summary>رسم مقترح = نسبة من المتحصل بعد تذكير بسقف شهري. رقم للعرض فقط، لا يُحصَّل تلقائياً.</summary>
    public decimal SuggestedFeePercent { get; set; }
    public decimal SuggestedFeeCapMonthly { get; set; }
    public decimal SuggestedFee { get; set; }
}
