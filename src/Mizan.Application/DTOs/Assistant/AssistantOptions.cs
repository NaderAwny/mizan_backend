namespace Mizan.Application.DTOs.Assistant;

public class AssistantOptions
{
    public const string SectionName = "Assistant";

    public int SessionIdleMinutes { get; set; } = 15;
    public int PendingActionMinutes { get; set; } = 5;
    public int PendingActionRetentionMinutes { get; set; } = 10;
    public int MaxHistoryMessages { get; set; } = 6;
    public decimal MaxAmount { get; set; } = 10_000_000m;
    public double MinConfidence { get; set; } = 0.5;
    public int RateLimitPerMinute { get; set; } = 20;
    public int MaxTextLength { get; set; } = 500;

    /// <summary>سقف أوامر المساعد اليومي لكل مستخدم (بتوقيت مصر). صفر أو أقل = من غير سقف.</summary>
    public int DailyCommandLimit { get; set; } = 100;
}
