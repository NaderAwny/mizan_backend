using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Reminders;
using Mizan.Application.DTOs.Reports;
using Mizan.Application.Interfaces;
using Mizan.Core.Enums;
using Mizan.Core.Exceptions;
using Mizan.Core.Interfaces;
using Mizan.Core.Time;

namespace Mizan.Application.Services;

public class ResultsReportService : IResultsReportService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly ResultsBillingOptions _billingOptions;

    public ResultsReportService(
        IUnitOfWork unitOfWork,
        IOptions<ResultsBillingOptions>? billingOptions = null)
    {
        _unitOfWork = unitOfWork;
        _billingOptions = billingOptions?.Value ?? new ResultsBillingOptions();
    }

    public async Task<ResultsReportResponse> GetResultsAsync(
        Guid ownerUserId,
        string period,
        CancellationToken cancellationToken = default)
    {
        var normalizedPeriod = period?.Trim().ToLowerInvariant();
        int days = normalizedPeriod switch
        {
            "week" => 7,
            "month" => 30,
            _ => throw new BadRequestException("period يجب أن يكون week أو month")
        };

        var toUtc = DateTime.UtcNow;
        var fromUtc = toUtc.AddDays(-days);

        // تذكيرات مرسلة من بداية الفترة؛ ونبص قبلها بـ 7 أيام كمان عشان قسط اتدفع
        // جوه الفترة بعد تذكير اتبعت قبل بدايتها يتحسب صح.
        var sent = await _unitOfWork.OutboundReminders.GetSentByOwnerSinceAsync(
            ownerUserId, fromUtc.AddDays(-7), cancellationToken);

        int remindersSent = sent.Count(r => r.SentAt.HasValue && r.SentAt.Value >= fromUtc);

        var paidAfterReminder = sent
            .Where(r => r.SentAt.HasValue
                     && r.Installment?.PaidAt != null
                     && r.Installment.PaidAt.Value >= r.SentAt.Value
                     && r.Installment.PaidAt.Value <= r.SentAt.Value.AddDays(7)
                     && r.Installment.PaidAt.Value >= fromUtc
                     && r.Installment.PaidAt.Value <= toUtc)
            .GroupBy(r => r.InstallmentId)
            .Select(g => g.First().Installment!)
            .ToList();

        // المتأخر الحالي: أقساط Pending استحقاقها قبل النهاردة بتوقيت مصر.
        var today = EgyptTime.TodayLocal();
        var (todayStartUtc, _) = EgyptTime.LocalDateRangeToUtc(today, today);
        var overdue = await _unitOfWork.Installments.GetPendingByDueRangeAsync(
            DateTime.MinValue, todayStartUtc, ownerUserId, cancellationToken);

        return new ResultsReportResponse
        {
            Period = normalizedPeriod!,
            FromUtc = fromUtc,
            ToUtc = toUtc,
            RemindersSent = remindersSent,
            InstallmentsPaidAfterReminder = paidAfterReminder.Count,
            CollectedAfterReminder = paidAfterReminder.Sum(i => i.Amount),
            OverdueCount = overdue.Count,
            OverdueAmount = overdue.Sum(i => i.Amount)
        };
    }

    public async Task<MonthlyResultsReportResponse> GetMonthlyResultsAsync(
        Guid ownerUserId,
        int year,
        int month,
        CancellationToken cancellationToken = default)
    {
        if (year < 2020 || year > 2100 || month < 1 || month > 12)
            throw new BadRequestException("year/month غير صالحين");

        var monthStartLocal = new DateTime(year, month, 1);
        var monthEndLocal = monthStartLocal.AddMonths(1).AddDays(-1);
        var (fromUtc, toUtcExclusive) = EgyptTime.LocalDateRangeToUtc(monthStartLocal, monthEndLocal);

        // نهاية القياس: آخر الشهر أو الآن لو الشهر الحالي لسه شغال.
        var measureEndUtc = toUtcExclusive < DateTime.UtcNow ? toUtcExclusive : DateTime.UtcNow;

        var sent = await _unitOfWork.OutboundReminders.GetSentByOwnerSinceAsync(
            ownerUserId, fromUtc.AddDays(-7), cancellationToken);

        int remindersSent = sent.Count(r =>
            r.SentAt.HasValue && r.SentAt.Value >= fromUtc && r.SentAt.Value < toUtcExclusive);

        var paidAfterReminder = sent
            .Where(r => r.SentAt.HasValue
                     && r.Installment?.PaidAt != null
                     && r.Installment.PaidAt.Value >= r.SentAt.Value
                     && r.Installment.PaidAt.Value <= r.SentAt.Value.AddDays(7)
                     && r.Installment.PaidAt.Value >= fromUtc
                     && r.Installment.PaidAt.Value < toUtcExclusive)
            .GroupBy(r => r.InstallmentId)
            .Select(g => g.First().Installment!)
            .ToList();

        decimal collected = paidAfterReminder.Sum(i => i.Amount);

        // نسبة المتأخرات عند لحظة معينة بقدر ما تسمح البيانات:
        // قسط مستحق قبل اللحظة ولسه ما اتدفعش عندها (PaidAt فاضي أو بعدها) من إجمالي المستحق قبلها.
        var allInstallments = await _unitOfWork.Installments.GetByOwnerAsync(ownerUserId, cancellationToken);

        var (startCount, startAmount, startRatio) = OverdueAt(allInstallments, fromUtc);
        var (endCount, endAmount, endRatio) = OverdueAt(allInstallments, measureEndUtc);

        return new MonthlyResultsReportResponse
        {
            Year = year,
            Month = month,
            FromUtc = fromUtc,
            ToUtcExclusive = toUtcExclusive,
            RemindersSent = remindersSent,
            InstallmentsPaidAfterReminder = paidAfterReminder.Count,
            CollectedAfterReminder = collected,
            OverdueCount = endCount,
            OverdueAmount = endAmount,
            OverdueCountAtMonthStart = startCount,
            OverdueAmountAtMonthStart = startAmount,
            OverdueRatioAtMonthStart = startRatio,
            OverdueCountAtMonthEnd = endCount,
            OverdueAmountAtMonthEnd = endAmount,
            OverdueRatioAtMonthEnd = endRatio,
            SuggestedFeePercent = _billingOptions.FeePercent,
            SuggestedFeeCapMonthly = _billingOptions.FeeCapMonthly,
            SuggestedFee = CalculateSuggestedFee(
                collected, _billingOptions.FeePercent, _billingOptions.FeeCapMonthly)
        };
    }

    /// <summary>رسم مقترح كرقم فقط: نسبة من المتحصل بعد تذكير، بسقف شهري اختياري (صفر = من غير سقف).</summary>
    public static decimal CalculateSuggestedFee(decimal collectedAfterReminder, decimal feePercent, decimal feeCapMonthly)
    {
        if (collectedAfterReminder <= 0 || feePercent <= 0)
            return 0m;

        decimal fee = Math.Round(collectedAfterReminder * feePercent / 100m, 2);
        if (feeCapMonthly > 0 && fee > feeCapMonthly)
            fee = feeCapMonthly;

        return fee;
    }

    private static (int Count, decimal Amount, decimal Ratio) OverdueAt(
        IReadOnlyList<Core.Entities.Installment> installments,
        DateTime atUtc)
    {
        var dueBefore = installments
            .Where(i => i.DueDate < atUtc && i.Status != InstallmentStatus.Voided)
            .ToList();

        var overdue = dueBefore
            .Where(i => i.PaidAt == null || i.PaidAt.Value >= atUtc)
            .ToList();

        decimal totalDueAmount = dueBefore.Sum(i => i.Amount);
        decimal overdueAmount = overdue.Sum(i => i.Amount);
        decimal ratio = totalDueAmount > 0
            ? Math.Round(overdueAmount / totalDueAmount, 4)
            : 0m;

        return (overdue.Count, overdueAmount, ratio);
    }
}
