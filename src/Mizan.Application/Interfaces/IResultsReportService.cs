using Mizan.Application.DTOs.Reminders;

namespace Mizan.Application.Interfaces;

public interface IResultsReportService
{
    /// <summary>تقرير نتيجة التحصيل بعد التذكير. period: "week" (7 أيام) أو "month" (30 يوم).</summary>
    Task<ResultsReportResponse> GetResultsAsync(Guid ownerUserId, string period, CancellationToken cancellationToken = default);

    /// <summary>تقرير نتيجة شهري تقويمي (بتوقيت مصر) قابل للفوترة مع رسم مقترح كرقم فقط.</summary>
    Task<MonthlyResultsReportResponse> GetMonthlyResultsAsync(
        Guid ownerUserId,
        int year,
        int month,
        CancellationToken cancellationToken = default);
}
