namespace Mizan.Core.Enums;

public enum OutboundReminderStatus
{
    Queued = 0,
    Sent = 1,
    Delivered = 2,
    Replied = 3,
    Failed = 4,
    Cancelled = 5,
    Skipped = 6
}
