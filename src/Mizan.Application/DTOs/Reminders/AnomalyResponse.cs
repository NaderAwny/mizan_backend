namespace Mizan.Application.DTOs.Reminders;

/// <summary>تنبيه شذوذ بسيط بقواعد واضحة يظهر ضمن ملخص الصبح (مرة يومياً كحد أقصى).</summary>
public class AnomalyResponse
{
    /// <summary>late_vs_pattern | sales_drop | vip_absent</summary>
    public string Type { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public Guid? ContactId { get; set; }
}
