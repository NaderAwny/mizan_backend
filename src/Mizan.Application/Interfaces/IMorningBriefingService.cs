namespace Mizan.Application.Interfaces;

public interface IMorningBriefingService
{
    /// <summary>يبعت ملخص الصبح لكل مالك نشط عنده حاجة تستحق التنبيه، مرة واحدة في اليوم. يرجع عدد الملخصات المرسلة.</summary>
    Task<int> SendDailyBriefingsAsync(CancellationToken cancellationToken = default);
}
