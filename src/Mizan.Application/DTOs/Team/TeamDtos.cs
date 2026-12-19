namespace Mizan.Application.DTOs.Team;

public class TeamOverviewResponse
{
    /// <summary>assistant | autopilot</summary>
    public string Mode { get; set; } = "assistant";
    public List<AgentStatusDto> Agents { get; set; } = new();
    public MorningReportDto MorningReport { get; set; } = new();
    public WeeklyProofDto WeeklyProof { get; set; } = new();
    public AgentSettingsDto Settings { get; set; } = new();
}

public class AgentStatusDto
{
    /// <summary>manager | collections | sales | support | accountant</summary>
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;

    /// <summary>active | idle | needs_attention</summary>
    public string Status { get; set; } = "idle";
    public string StatusText { get; set; } = string.Empty;

    /// <summary>آخر نشاط حقيقي من البيانات، أو null لو مفيش.</summary>
    public DateTime? LastActivityAt { get; set; }
    public string? LastActivityText { get; set; }
}

public class MorningReportDto
{
    /// <summary>تاريخ التقرير بتوقيت مصر YYYY-MM-DD</summary>
    public string Date { get; set; } = string.Empty;

    /// <summary>إجمالي الأقساط المستحقة النهارده (تحصيل اليوم المتوقع).</summary>
    public decimal DueTodayAmount { get; set; }
    public int DueTodayCount { get; set; }

    public decimal OverdueAmount { get; set; }
    public int OverdueCount { get; set; }

    /// <summary>أهم اسم النهارده: أكبر قسط متأخر/مستحق، أو null.</summary>
    public string? TopContactName { get; set; }
    public decimal? TopContactAmount { get; set; }
    public int? TopContactDaysOverdue { get; set; }

    public string Summary { get; set; } = string.Empty;
}

public class WeeklyProofDto
{
    public string FromDate { get; set; } = string.Empty;
    public string ToDate { get; set; } = string.Empty;

    /// <summary>تحصيلات مسجلة فعلاً آخر 7 أيام (عمليات InstallmentCollection).</summary>
    public decimal CollectedAmount { get; set; }
    public int CollectionsCount { get; set; }

    /// <summary>أقساط اتعلمت مدفوعة آخر 7 أيام.</summary>
    public decimal InstallmentsPaidAmount { get; set; }
    public int InstallmentsPaidCount { get; set; }

    public int PromisesMade { get; set; }
    public int PromisesKept { get; set; }

    public string Summary { get; set; } = string.Empty;
}

public class AgentSettingsDto
{
    /// <summary>assistant | autopilot</summary>
    public string Mode { get; set; } = "assistant";
    public int MaxPostponeDays { get; set; }
    public decimal MaxDiscountPercent { get; set; }

    /// <summary>أرقام/أسماء ممنوع التواصل معاهم.</summary>
    public List<string> DoNotContact { get; set; } = new();
    public DateTime? UpdatedAt { get; set; }
}

public class UpdateAgentSettingsRequest
{
    public string Mode { get; set; } = "assistant";
    public int MaxPostponeDays { get; set; }
    public decimal MaxDiscountPercent { get; set; }
    public List<string>? DoNotContact { get; set; }
}

public class CollectionsResponse
{
    public List<OverdueCustomerDto> Items { get; set; } = new();
    public decimal TotalOverdueAmount { get; set; }
    public List<CollectionPromiseDto> Promises { get; set; } = new();
}

public class OverdueCustomerDto
{
    public Guid? ContactId { get; set; }
    public string ContactName { get; set; } = string.Empty;
    public string? PhoneNumber { get; set; }
    public bool HasValidPhone { get; set; }
    public bool DoNotContact { get; set; }
    public decimal TotalOverdueAmount { get; set; }
    public int OverdueInstallmentsCount { get; set; }
    public int MaxDaysOverdue { get; set; }
    public Guid? OldestInstallmentId { get; set; }

    /// <summary>gentle (1-7) | firm (8-30) | escalated (31+)</summary>
    public string Stage { get; set; } = "gentle";
    public string StageText { get; set; } = string.Empty;

    /// <summary>رسالة جاهزة للنسخ/الإرسال اليدوي — السيرفر مش بيبعتها في المرحلة دي.</summary>
    public string SuggestedMessage { get; set; } = string.Empty;
}

public class CollectionPromiseDto
{
    public Guid Id { get; set; }
    public Guid? ContactId { get; set; }
    public string ContactName { get; set; } = string.Empty;
    public string? PhoneNumber { get; set; }
    public Guid? InstallmentId { get; set; }
    public decimal Amount { get; set; }

    /// <summary>YYYY-MM-DD</summary>
    public string PromisedDate { get; set; } = string.Empty;

    /// <summary>pending | kept | broken | cancelled</summary>
    public string Status { get; set; } = "pending";
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class CreateCollectionPromiseRequest
{
    public Guid? ContactId { get; set; }
    public string ContactName { get; set; } = string.Empty;
    public string? PhoneNumber { get; set; }
    public Guid? InstallmentId { get; set; }
    public decimal Amount { get; set; }

    /// <summary>YYYY-MM-DD</summary>
    public string PromisedDate { get; set; } = string.Empty;
    public string? Note { get; set; }
}

public class UpdateCollectionPromiseStatusRequest
{
    /// <summary>pending | kept | broken | cancelled</summary>
    public string Status { get; set; } = string.Empty;
}
