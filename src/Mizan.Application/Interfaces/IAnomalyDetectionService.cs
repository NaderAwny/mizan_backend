using Mizan.Application.DTOs.Reminders;

namespace Mizan.Application.Interfaces;

public interface IAnomalyDetectionService
{
    /// <summary>
    /// كشف شذوذ بسيط بقواعد واضحة: عميل اتأخر عن نمطه، مبيعات نازلة، عميل VIP غايب.
    /// يُعرض ضمن ملخص الصبح مرة يومياً كحد أقصى حتى لا يزعج المالك بتكرار.
    /// </summary>
    Task<IReadOnlyList<AnomalyResponse>> GetAnomaliesAsync(
        Guid ownerUserId,
        CancellationToken cancellationToken = default);
}
