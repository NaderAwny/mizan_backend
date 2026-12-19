namespace Mizan.Application.DTOs.Ledger;

/// <summary>نتيجة مسح صورة دفتر الديون — للمراجعة بس، مفيش أي تسجيل بيحصل منها.</summary>
public class LedgerScanResponse
{
    public List<LedgerLineDto> Lines { get; set; } = new();
}

public class LedgerLineDto
{
    public string CustomerName { get; set; } = string.Empty;
    public string? PhoneNumber { get; set; }

    /// <summary>
    /// "sale" (بيع بالأجل: العميل مديون للمحل) أو "purchase" (شراء بالأجل:
    /// المحل مديون للشخص) أو null لو الاتجاه مش واضح من الدفتر — الموبايل
    /// بيعبّي نوع العملية منه في شاشة المراجعة، وnull يعني صاحب المحل
    /// يختاره بنفسه. أي قيمة تانية من النموذج بتتنضف لـ null.
    /// </summary>
    public string? OperationType { get; set; }
    public decimal? Amount { get; set; }
    public int? InstallmentsCount { get; set; }
    public decimal? InstallmentAmount { get; set; }

    /// <summary>YYYY-MM-DD أو null لو مش مقروء بوضوح.</summary>
    public string? DueDate { get; set; }

    /// <summary>محسوب في السيرفر بتوقيت مصر: تاريخ الاستحقاق قبل النهارده.</summary>
    public bool IsOverdue { get; set; }

    /// <summary>0..1</summary>
    public double Confidence { get; set; }

    public string? Note { get; set; }
}
