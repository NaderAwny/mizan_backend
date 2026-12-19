using Microsoft.EntityFrameworkCore;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Interfaces;

namespace Mizan.Infrastructure.Persistence.Repositories;

public class CompanyFlowRepository : ICompanyFlowRepository
{
    private readonly MizanDbContext _context;

    public CompanyFlowRepository(MizanDbContext context)
    {
        _context = context;
    }

    public async Task<CompanyFlow?> GetByOwnerAsync(
        Guid ownerUserId,
        CancellationToken cancellationToken = default)
    {
        return await _context.CompanyFlows
            .FirstOrDefaultAsync(f => f.OwnerUserId == ownerUserId, cancellationToken);
    }

    public async Task AddAsync(CompanyFlow flow, CancellationToken cancellationToken = default)
    {
        await _context.CompanyFlows.AddAsync(flow, cancellationToken);
    }

    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<OverdueInstallmentRow>> GetOverdueInstallmentsAsync(
        Guid ownerUserId,
        DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        // قراءة فقط للتجربة الجافة: أقساط صاحب المحل المتأخرة فعلًا.
        return await _context.Installments
            .AsNoTracking()
            .Where(i =>
                (i.Status == InstallmentStatus.Pending || i.Status == InstallmentStatus.Overdue) &&
                i.DueDate < nowUtc &&
                i.Transaction != null &&
                i.Transaction.OwnerUserId == ownerUserId &&
                i.Transaction.IsActive)
            .OrderBy(i => i.DueDate)
            .Select(i => new OverdueInstallmentRow(
                i.Transaction!.Contact != null && i.Transaction.Contact.Name != string.Empty
                    ? i.Transaction.Contact.Name
                    : i.Transaction.PartyName,
                i.Amount,
                i.DueDate,
                i.Transaction.Contact != null ? i.Transaction.Contact.PhoneNumber : null,
                i.Transaction.Contact != null ? i.Transaction.Contact.ContactEmail : null))
            .ToListAsync(cancellationToken);
    }
}
