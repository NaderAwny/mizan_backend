using Mizan.Application.DTOs.Ledger;

namespace Mizan.Application.Interfaces;

/// <summary>
/// مسح صورة دفتر الديون. الخدمة دي مفيهاش UnitOfWork أصلاً،
/// فمستحيل تسجّل أي حاجة — النتيجة للمراجعة والتأكيد اليدوي بس.
/// </summary>
public interface ILedgerScanService
{
    Task<LedgerScanResponse> ScanAsync(byte[] imageBytes, string mimeType, CancellationToken cancellationToken = default);
}
