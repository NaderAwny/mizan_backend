using System.Globalization;
using Microsoft.Extensions.Logging;
using Mizan.Application.DTOs.Ledger;
using Mizan.Application.Helpers;
using Mizan.Application.Interfaces;
using Mizan.Core.Exceptions;
using Mizan.Core.Time;

namespace Mizan.Application.Services;

/// <summary>
/// مسح دفتر الديون المصوّر. مفيش UnitOfWork هنا أصلاً فمستحيل أي تسجيل يحصل —
/// النتيجة سطور للمراجعة، وصاحب المحل يأكدها بنفسه من التطبيق.
/// التنضيف صارم: أي قيمة مش واثقين منها بترجع null بدل رقم مخترع.
/// </summary>
public class LedgerScanService : ILedgerScanService
{
    public const int MaxImageBytes = 8 * 1024 * 1024;
    private const int MaxLines = 100;
    private const decimal MaxAmount = 10_000_000m;

    private readonly IGeminiClient _geminiClient;
    private readonly ILogger<LedgerScanService> _logger;

    public LedgerScanService(IGeminiClient geminiClient, ILogger<LedgerScanService> logger)
    {
        _geminiClient = geminiClient;
        _logger = logger;
    }

    public async Task<LedgerScanResponse> ScanAsync(
        byte[] imageBytes,
        string mimeType,
        CancellationToken cancellationToken = default)
    {
        if (imageBytes == null || imageBytes.Length == 0)
            throw new BadRequestException("الصورة مطلوبة.");

        if (imageBytes.Length > MaxImageBytes)
            throw new BadRequestException("حجم الصورة أكبر من 8 ميجا. صوّر بجودة أقل أو قصّ الصورة.");

        LedgerScanResponse raw;
        try
        {
            raw = await _geminiClient.ScanLedgerAsync(imageBytes, mimeType, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Ledger scan failed");
            throw new BadRequestException("مش قادر أقرأ الدفتر دلوقتي. جرّب صورة أوضح أو حاول بعد شوية.");
        }

        return new LedgerScanResponse { Lines = Sanitize(raw?.Lines) };
    }

    /// <summary>تنضيف صارم لسطور النموذج قبل ما توصل للموبايل.</summary>
    public static List<LedgerLineDto> Sanitize(List<LedgerLineDto>? lines)
    {
        var today = EgyptTime.TodayLocal().Date;
        var result = new List<LedgerLineDto>();

        foreach (var line in (lines ?? new List<LedgerLineDto>()).Take(MaxLines))
        {
            var name = CleanText(line.CustomerName, 100);
            if (string.IsNullOrWhiteSpace(name))
                continue; // سطر من غير اسم = مش سطر دين

            var dueDate = ParseDueDate(line.DueDate);
            result.Add(new LedgerLineDto
            {
                CustomerName = name,
                PhoneNumber = EgyptianPhone.TryNormalize(line.PhoneNumber),
                OperationType = CleanOperationType(line.OperationType),
                Amount = CleanAmount(line.Amount),
                InstallmentsCount = line.InstallmentsCount is >= 2 and <= 500
                    ? line.InstallmentsCount
                    : null,
                InstallmentAmount = CleanAmount(line.InstallmentAmount),
                DueDate = dueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                IsOverdue = dueDate.HasValue && dueDate.Value.Date < today,
                Confidence = Math.Clamp(line.Confidence, 0d, 1d),
                Note = CleanText(line.Note, 200)
            });
        }

        return result;
    }

    /// <summary>
    /// تنضيف صارم لنوع العملية: sale/purchase بس (أو بيع/شراء بالعربي
    /// زي ما هي) — أي حاجة تانية أو غامضة بترجع null عشان شاشة
    /// المراجعة تطلب النوع من صاحب المحل بدل ما نخمّنه.
    /// </summary>
    public static string? CleanOperationType(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            "sale" or "بيع" => "sale",
            "purchase" or "شراء" => "purchase",
            _ => null
        };

    private static decimal? CleanAmount(decimal? amount) =>
        amount.HasValue && amount.Value > 0m && amount.Value <= MaxAmount
            ? Math.Round(amount.Value, 2)
            : null;

    private static string? CleanText(string? text, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var cleaned = string.Join(" ", text.Split(
            new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)).Trim();
        return cleaned.Length <= maxLength ? cleaned : cleaned[..maxLength].Trim();
    }

    private static DateTime? ParseDueDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return DateTime.TryParseExact(
            value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date)
            ? date.Date
            : null;
    }
}
