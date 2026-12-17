using Mizan.Application.DTOs.Reminders;
using Mizan.Application.Interfaces;
using Mizan.Core.Enums;
using Mizan.Core.Interfaces;
using Mizan.Core.Time;

namespace Mizan.Application.Services;

/// <summary>
/// كشف شذوذ بسيط بقواعد واضحة وقابلة للاختبار (Sprint 4)، من غير AI:
/// عميل كان ملتزماً واتأخر عن نمطه، مبيعات أسبوع نازلة بحدة، عميل VIP غايب.
/// النتائج تُعرض ضمن ملخص الصبح مرة يومياً كحد أقصى حتى لا تتكرر وتزعج.
/// </summary>
public class AnomalyDetectionService : IAnomalyDetectionService
{
    private const int MaxAnomalies = 5;
    private const int MinPaidInstallmentsForPattern = 3;
    private const double MaxAverageDelayDaysForPattern = 2;
    private const int LateVsPatternOverdueDays = 7;
    private const decimal MinPreviousWeekSalesForDrop = 1000m;
    private const decimal SalesDropRatio = 0.7m;
    private const int VipAbsentDays = 30;

    private readonly IUnitOfWork _unitOfWork;

    public AnomalyDetectionService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<IReadOnlyList<AnomalyResponse>> GetAnomaliesAsync(
        Guid ownerUserId,
        CancellationToken cancellationToken = default)
    {
        var today = EgyptTime.TodayLocal();
        var anomalies = new List<AnomalyResponse>();

        var installments = await _unitOfWork.Installments.GetByOwnerAsync(ownerUserId, cancellationToken);
        anomalies.AddRange(DetectLateVsPattern(installments, today));

        var transactions = await _unitOfWork.Transactions.GetByOwnerSinceAsync(
            ownerUserId, DateTime.UtcNow.AddDays(-21), cancellationToken);
        var salesDrop = DetectSalesDrop(transactions, today);
        if (salesDrop != null)
            anomalies.Add(salesDrop);

        var contacts = await _unitOfWork.Contacts.GetByOwnerAsync(ownerUserId, cancellationToken);
        anomalies.AddRange(DetectVipAbsent(contacts, today));

        return anomalies.Take(MaxAnomalies).ToList();
    }

    private static List<AnomalyResponse> DetectLateVsPattern(
        IReadOnlyList<Core.Entities.Installment> installments,
        DateTime todayLocal)
    {
        var result = new List<AnomalyResponse>();

        var byContact = installments
            .Where(i => i.Transaction?.ContactId != null)
            .GroupBy(i => i.Transaction!.ContactId!.Value);

        foreach (var group in byContact)
        {
            var paid = group
                .Where(i => i.Status == InstallmentStatus.Paid && i.PaidAt.HasValue)
                .ToList();
            if (paid.Count < MinPaidInstallmentsForPattern)
                continue;

            double averageDelayDays = paid.Average(i => (i.PaidAt!.Value - i.DueDate).TotalDays);
            if (averageDelayDays > MaxAverageDelayDaysForPattern)
                continue;

            var latePending = group
                .Where(i => i.Status == InstallmentStatus.Pending)
                .Select(i => new
                {
                    Installment = i,
                    DaysOverdue = (todayLocal - EgyptTime.ToLocalDate(i.DueDate)).Days
                })
                .Where(x => x.DaysOverdue >= LateVsPatternOverdueDays)
                .OrderByDescending(x => x.DaysOverdue)
                .FirstOrDefault();

            if (latePending == null)
                continue;

            var contact = latePending.Installment.Transaction!.Contact;
            var contactName = contact?.Name ?? latePending.Installment.Transaction!.PartyName;

            result.Add(new AnomalyResponse
            {
                Type = "late_vs_pattern",
                Title = "عميل اتأخر عن نمطه",
                Message = $"{contactName} كان بيدفع في معاده عادة، ودلوقتي قسطه " +
                          $"{latePending.Installment.Amount:G29} جنيه متأخر {latePending.DaysOverdue} يوم.",
                ContactId = group.Key
            });
        }

        return result;
    }

    private static AnomalyResponse? DetectSalesDrop(
        IReadOnlyList<Core.Entities.Transaction> transactions,
        DateTime todayLocal)
    {
        var sales = transactions
            .Where(t => t.Type == TransactionType.Sale
                     || t.Type == TransactionType.InstallmentCollection)
            .Select(t => new { t.Amount, DateLocal = EgyptTime.ToLocalDate(t.TransactionDate) })
            .ToList();

        decimal currentWeek = sales
            .Where(s => s.DateLocal > todayLocal.AddDays(-7) && s.DateLocal <= todayLocal)
            .Sum(s => s.Amount);
        decimal previousWeek = sales
            .Where(s => s.DateLocal > todayLocal.AddDays(-14) && s.DateLocal <= todayLocal.AddDays(-7))
            .Sum(s => s.Amount);

        if (previousWeek < MinPreviousWeekSalesForDrop)
            return null;
        if (currentWeek > previousWeek * SalesDropRatio)
            return null;

        int dropPercent = (int)Math.Round((1m - currentWeek / previousWeek) * 100m);

        return new AnomalyResponse
        {
            Type = "sales_drop",
            Title = "مبيعات الأسبوع نازلة",
            Message = $"مبيعات آخر 7 أيام {currentWeek:G29} جنيه، نازلة {dropPercent}% " +
                      $"عن الأسبوع اللي قبله ({previousWeek:G29} جنيه).",
            ContactId = null
        };
    }

    private static List<AnomalyResponse> DetectVipAbsent(
        IReadOnlyList<Core.Entities.Contact> contacts,
        DateTime todayLocal)
    {
        var result = new List<AnomalyResponse>();

        foreach (var contact in contacts.Where(c => c.IsVip))
        {
            var lastTransaction = contact.Transactions
                .Where(t => t.IsActive)
                .OrderByDescending(t => t.TransactionDate)
                .FirstOrDefault();

            DateTime lastActivityLocal = lastTransaction != null
                ? EgyptTime.ToLocalDate(lastTransaction.TransactionDate)
                : EgyptTime.ToLocalDate(contact.CreatedAt);

            int absentDays = (todayLocal - lastActivityLocal).Days;
            if (absentDays < VipAbsentDays)
                continue;

            result.Add(new AnomalyResponse
            {
                Type = "vip_absent",
                Title = "عميل VIP غايب",
                Message = $"{contact.Name} من عملائك المميزين ومفيش تعامل معاه من {absentDays} يوم.",
                ContactId = contact.Id
            });
        }

        return result;
    }
}
