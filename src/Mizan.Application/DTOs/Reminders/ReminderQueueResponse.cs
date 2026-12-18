using Mizan.Core.Enums;

namespace Mizan.Application.DTOs.Reminders;

public class ReminderQueueItemResponse
{
    public Guid Id { get; set; }
    public Guid ContactId { get; set; }
    public string ContactName { get; set; } = string.Empty;
    public string PhoneNumber { get; set; } = string.Empty;
    public bool WhatsAppOptIn { get; set; }
    public Guid InstallmentId { get; set; }
    public decimal Amount { get; set; }
    public DateTime DueDate { get; set; }
    public int DaysOverdue { get; set; }
    public string Stage { get; set; } = string.Empty;
    public ReminderChannel Channel { get; set; }
    public OutboundReminderStatus Status { get; set; }
    public string MessageText { get; set; } = string.Empty;
    public string WhatsAppUrl { get; set; } = string.Empty;
    public DateTime QueuedAt { get; set; }
}

public class TodayReminderQueueResponse
{
    public List<ReminderQueueItemResponse> Items { get; set; } = new();
    public int TotalCount { get; set; }
    public DateTime Date { get; set; }
}

public class ReminderActionResponse
{
    public Guid Id { get; set; }
    public OutboundReminderStatus Status { get; set; }
    public DateTime? SentAt { get; set; }
}

public class SkipReminderRequest
{
    public string? Reason { get; set; }
}
