namespace Mizan.Application.DTOs.Reminders;

public class ResultsReportResponse
{
    public string Period { get; set; } = string.Empty;
    public DateTime FromUtc { get; set; }
    public DateTime ToUtc { get; set; }
    public int RemindersSent { get; set; }
    public int InstallmentsPaidAfterReminder { get; set; }
    public decimal CollectedAfterReminder { get; set; }
    public int OverdueCount { get; set; }
    public decimal OverdueAmount { get; set; }
}
