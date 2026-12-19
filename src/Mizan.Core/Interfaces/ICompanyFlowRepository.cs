using Mizan.Core.Entities;

namespace Mizan.Core.Interfaces;

/// <summary>صف قسط متأخر للتجربة الجافة فقط (قراءة، بدون أي إرسال).</summary>
public record OverdueInstallmentRow(
    string CustomerName,
    decimal Amount,
    DateTime DueDate,
    string? PhoneNumber,
    string? ContactEmail);

public interface ICompanyFlowRepository
{
    Task<CompanyFlow?> GetByOwnerAsync(Guid ownerUserId, CancellationToken cancellationToken = default);
    Task AddAsync(CompanyFlow flow, CancellationToken cancellationToken = default);
    Task SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>أقساط المستخدم المتأخرة فعلًا حتى الآن (Pending/Overdue وميعادها فات).</summary>
    Task<IReadOnlyList<OverdueInstallmentRow>> GetOverdueInstallmentsAsync(
        Guid ownerUserId,
        DateTime nowUtc,
        CancellationToken cancellationToken = default);
}
