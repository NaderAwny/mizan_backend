using Microsoft.EntityFrameworkCore;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Interfaces;

namespace Mizan.Infrastructure.Persistence.Repositories;

public class CompanyRepository : ICompanyRepository
{
    private readonly MizanDbContext _context;

    public CompanyRepository(MizanDbContext context) => _context = context;

    public Task<User?> GetOwnerAsync(Guid ownerUserId, CancellationToken ct = default)
        => _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == ownerUserId, ct);

    public async Task<string?> GetShopNameAsync(Guid ownerUserId, CancellationToken ct = default)
        => await _context.Shops.AsNoTracking()
            .Where(s => s.OwnerId == ownerUserId)
            .Select(s => s.ShopName)
            .FirstOrDefaultAsync(ct);

    public Task<Contact?> GetContactAsync(Guid ownerUserId, Guid contactId, CancellationToken ct = default)
        => _context.Contacts.FirstOrDefaultAsync(
            c => c.Id == contactId && c.OwnerUserId == ownerUserId && c.IsActive, ct);

    public async Task<IReadOnlyList<CompanyInstallmentRow>> GetContactInstallmentsAsync(
        Guid ownerUserId, Guid contactId, CancellationToken ct = default)
        => await Project(InstallmentQuery()
            .Where(i => i.Transaction!.OwnerUserId == ownerUserId && i.Transaction.ContactId == contactId)
            .OrderBy(i => i.DueDate))
            .ToListAsync(ct);

    public async Task<CompanyInstallmentRow?> GetInstallmentAsync(
        Guid ownerUserId, Guid installmentId, CancellationToken ct = default)
        => await Project(InstallmentQuery()
            .Where(i => i.Id == installmentId && i.Transaction!.OwnerUserId == ownerUserId))
            .FirstOrDefaultAsync(ct);

    public Task<Installment?> GetInstallmentEntityAsync(Guid installmentId, CancellationToken ct = default)
        => _context.Installments.FirstOrDefaultAsync(i => i.Id == installmentId, ct);

    public async Task<IReadOnlyList<CompanyInstallmentRow>> GetDueInstallmentsAsync(
        Guid ownerUserId, DateTime dueFrom, DateTime dueToExclusive, CancellationToken ct = default)
        => await Project(InstallmentQuery()
            .Where(i => i.Transaction!.OwnerUserId == ownerUserId &&
                        i.DueDate >= dueFrom && i.DueDate < dueToExclusive)
            .OrderBy(i => i.DueDate))
            .ToListAsync(ct);

    private IQueryable<Installment> InstallmentQuery()
        => _context.Installments.AsNoTracking()
            .Where(i => i.Transaction != null && i.Transaction.IsActive);

    private static IQueryable<CompanyInstallmentRow> Project(IQueryable<Installment> query)
        => query.Select(i => new CompanyInstallmentRow(
                i.Id,
                i.TransactionId,
                i.Transaction!.ContactId,
                i.Transaction.Contact != null && i.Transaction.Contact.Name != string.Empty
                    ? i.Transaction.Contact.Name
                    : i.Transaction.PartyName,
                i.Transaction.Contact != null ? i.Transaction.Contact.PhoneNumber : null,
                i.Transaction.Contact != null ? i.Transaction.Contact.ContactEmail : null,
                i.Amount,
                i.DueDate,
                i.Status,
                i.PaidAt));

    public async Task<IReadOnlyList<CompanyFlow>> GetEnabledFlowsAsync(CancellationToken ct = default)
        => await _context.CompanyFlows.AsNoTracking().Where(f => f.Enabled).ToListAsync(ct);

    public async Task<CompanyStatsRow> GetStatsAsync(Guid ownerUserId, DateTime nowUtc, CancellationToken ct = default)
    {
        var overdue = _context.Installments.AsNoTracking().Where(i =>
            (i.Status == InstallmentStatus.Pending || i.Status == InstallmentStatus.Overdue) &&
            i.DueDate < nowUtc && i.Transaction != null &&
            i.Transaction.OwnerUserId == ownerUserId && i.Transaction.IsActive);
        var overdueCount = await overdue.CountAsync(ct);
        var overdueAmount = overdueCount == 0 ? 0m : await overdue.SumAsync(i => i.Amount, ct);
        var dueSoon = await _context.Installments.AsNoTracking().CountAsync(i =>
            (i.Status == InstallmentStatus.Pending || i.Status == InstallmentStatus.Overdue) &&
            i.DueDate >= nowUtc && i.DueDate < nowUtc.AddDays(3) &&
            i.Transaction != null && i.Transaction.OwnerUserId == ownerUserId && i.Transaction.IsActive, ct);

        var contacts = _context.Contacts.AsNoTracking()
            .Where(c => c.OwnerUserId == ownerUserId && c.IsActive);
        var contactsCount = await contacts.CountAsync(ct);
        var missingPhone = await contacts.CountAsync(c => c.PhoneNumber == null || c.PhoneNumber == string.Empty, ct);
        var missingEmail = await contacts.CountAsync(c => c.ContactEmail == null || c.ContactEmail == string.Empty, ct);
        var inactiveSince = nowUtc.AddDays(-60);
        var inactive = await contacts.CountAsync(c =>
            !_context.Transactions.Any(t => t.ContactId == c.Id && t.IsActive && t.TransactionDate >= inactiveSince), ct);

        var cardLinks = await _context.CustomerCardLinks.AsNoTracking().CountAsync(
            l => l.OwnerUserId == ownerUserId && l.RevokedAt == null && l.ExpiresAt > nowUtc, ct);
        var telegramLinked = await _context.TelegramLinks.AsNoTracking().CountAsync(
            l => l.OwnerUserId == ownerUserId && l.ChatId != null && l.OptedOutAt == null, ct);

        return new CompanyStatsRow(overdueCount, overdueAmount, dueSoon, missingPhone,
            missingEmail, inactive, contactsCount, cardLinks, telegramLinked);
    }

    public async Task AddActivityAsync(CompanyActivity activity, CancellationToken ct = default)
        => await _context.CompanyActivities.AddAsync(activity, ct);

    public async Task<IReadOnlyList<CompanyActivity>> ListActivityAsync(Guid ownerUserId, int take, CancellationToken ct = default)
        => await _context.CompanyActivities.AsNoTracking()
            .Where(a => a.OwnerUserId == ownerUserId)
            .OrderByDescending(a => a.CreatedAt).Take(take).ToListAsync(ct);

    public Task<CompanyActivity?> LastActivityAsync(Guid ownerUserId, CancellationToken ct = default)
        => _context.CompanyActivities.AsNoTracking()
            .Where(a => a.OwnerUserId == ownerUserId)
            .OrderByDescending(a => a.CreatedAt).FirstOrDefaultAsync(ct);

    public Task<bool> ActivityExistsAsync(Guid ownerUserId, string dedupeKey, CancellationToken ct = default)
        => _context.CompanyActivities.AsNoTracking().AnyAsync(
            a => a.OwnerUserId == ownerUserId && a.DedupeKey == dedupeKey, ct);

    public Task<int> CountMessagesAsync(Guid ownerUserId, Guid contactId, DateTime fromUtc, DateTime toUtc, CancellationToken ct = default)
        => _context.CompanyActivities.AsNoTracking().CountAsync(a =>
            a.OwnerUserId == ownerUserId && a.ContactId == contactId &&
            a.Type == "message_sent" && a.CreatedAt >= fromUtc && a.CreatedAt < toUtc, ct);

    public Task<CompanyActivity?> LastMessageToContactAsync(Guid ownerUserId, Guid contactId, CancellationToken ct = default)
        => _context.CompanyActivities.AsNoTracking()
            .Where(a => a.OwnerUserId == ownerUserId && a.ContactId == contactId && a.Type == "message_sent")
            .OrderByDescending(a => a.CreatedAt).FirstOrDefaultAsync(ct);

    public Task<bool> HasReplyAfterAsync(Guid ownerUserId, Guid contactId, DateTime afterUtc, CancellationToken ct = default)
        => _context.CompanyActivities.AsNoTracking().AnyAsync(a =>
            a.OwnerUserId == ownerUserId && a.ContactId == contactId &&
            a.Type == "customer_reply" && a.CreatedAt > afterUtc, ct);

    public async Task AddApprovalAsync(CompanyApproval approval, CancellationToken ct = default)
        => await _context.CompanyApprovals.AddAsync(approval, ct);

    public Task<CompanyApproval?> GetApprovalAsync(Guid ownerUserId, Guid approvalId, CancellationToken ct = default)
        => _context.CompanyApprovals.FirstOrDefaultAsync(
            a => a.Id == approvalId && a.OwnerUserId == ownerUserId, ct);

    public async Task<IReadOnlyList<CompanyApproval>> ListApprovalsAsync(
        Guid ownerUserId, string? status, int take, CancellationToken ct = default)
    {
        var query = _context.CompanyApprovals.AsNoTracking().Where(a => a.OwnerUserId == ownerUserId);
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(a => a.Status == status);
        return await query.OrderByDescending(a => a.CreatedAt).Take(take).ToListAsync(ct);
    }

    public Task<int> PendingApprovalsCountAsync(Guid ownerUserId, CancellationToken ct = default)
        => _context.CompanyApprovals.AsNoTracking().CountAsync(
            a => a.OwnerUserId == ownerUserId && a.Status == "pending", ct);

    public async Task<(decimal Sum, int Count)> CollectedAsync(
        Guid ownerUserId, DateTime fromUtc, DateTime toUtc, CancellationToken ct = default)
    {
        var query = _context.CompanyApprovals.AsNoTracking().Where(a =>
            a.OwnerUserId == ownerUserId && a.Status == "approved" &&
            a.DecidedAt != null && a.DecidedAt >= fromUtc && a.DecidedAt < toUtc);
        var count = await query.CountAsync(ct);
        var sum = count == 0 ? 0m : await query.SumAsync(a => a.Amount, ct);
        return (sum, count);
    }

    public Task<CompanyApproval?> FindPendingApprovalAsync(
        Guid ownerUserId, Guid? contactId, Guid? installmentId, string type, CancellationToken ct = default)
        => _context.CompanyApprovals.FirstOrDefaultAsync(a =>
            a.OwnerUserId == ownerUserId && a.Status == "pending" && a.Type == type &&
            a.ContactId == contactId && a.InstallmentId == installmentId, ct);

    public async Task AddPromiseAsync(CustomerPromise promise, CancellationToken ct = default)
        => await _context.CustomerPromises.AddAsync(promise, ct);

    public async Task<IReadOnlyList<CustomerPromise>> ActivePromisesAsync(Guid ownerUserId, CancellationToken ct = default)
        => await _context.CustomerPromises
            .Where(p => p.OwnerUserId == ownerUserId && p.Status == "active")
            .OrderBy(p => p.PromisedDate).ToListAsync(ct);

    public Task<int> PromisesOnDateCountAsync(Guid ownerUserId, DateTime localDate, CancellationToken ct = default)
    {
        var date = localDate.Date;
        return _context.CustomerPromises.AsNoTracking().CountAsync(p =>
            p.OwnerUserId == ownerUserId && p.Status == "active" &&
            p.PromisedDate >= date && p.PromisedDate < date.AddDays(1), ct);
    }

    public async Task AddCardLinkAsync(CustomerCardLink link, CancellationToken ct = default)
        => await _context.CustomerCardLinks.AddAsync(link, ct);

    public Task<CustomerCardLink?> GetCardLinkByHashAsync(string tokenHash, CancellationToken ct = default)
        => _context.CustomerCardLinks.FirstOrDefaultAsync(l => l.TokenHash == tokenHash, ct);

    public async Task<IReadOnlyList<CustomerCardLink>> ActiveCardLinksForContactAsync(
        Guid ownerUserId, Guid contactId, CancellationToken ct = default)
        => await _context.CustomerCardLinks
            .Where(l => l.OwnerUserId == ownerUserId && l.ContactId == contactId && l.RevokedAt == null)
            .ToListAsync(ct);

    public async Task AddPushSubscriptionAsync(CustomerCardPushSubscription sub, CancellationToken ct = default)
        => await _context.CustomerCardPushSubscriptions.AddAsync(sub, ct);

    public Task<CustomerCardPushSubscription?> GetPushSubscriptionAsync(Guid linkId, string endpoint, CancellationToken ct = default)
        => _context.CustomerCardPushSubscriptions.FirstOrDefaultAsync(
            s => s.LinkId == linkId && s.Endpoint == endpoint, ct);

    public async Task<IReadOnlyList<(CustomerCardLink Link, CustomerCardPushSubscription Sub)>>
        PushSubscriptionsForContactAsync(Guid ownerUserId, Guid contactId, CancellationToken ct = default)
    {
        var rows = await _context.CustomerCardPushSubscriptions
            .Join(_context.CustomerCardLinks, s => s.LinkId, l => l.Id, (s, l) => new { Sub = s, Link = l })
            .Where(x => x.Link.OwnerUserId == ownerUserId && x.Link.ContactId == contactId && x.Link.RevokedAt == null)
            .ToListAsync(ct);
        return rows.Select(x => (x.Link, x.Sub)).ToList();
    }

    public Task RemovePushSubscriptionAsync(CustomerCardPushSubscription sub, CancellationToken ct = default)
    {
        _context.CustomerCardPushSubscriptions.Remove(sub);
        return Task.CompletedTask;
    }

    public async Task AddTelegramLinkAsync(TelegramLink link, CancellationToken ct = default)
        => await _context.TelegramLinks.AddAsync(link, ct);

    public Task<TelegramLink?> GetTelegramByCodeHashAsync(string codeHash, CancellationToken ct = default)
        => _context.TelegramLinks.FirstOrDefaultAsync(l => l.CodeHash == codeHash, ct);

    public Task<TelegramLink?> GetTelegramLinkAsync(Guid ownerUserId, Guid? contactId, CancellationToken ct = default)
        => _context.TelegramLinks.FirstOrDefaultAsync(
            l => l.OwnerUserId == ownerUserId && l.ContactId == contactId, ct);

    public Task<TelegramLink?> GetTelegramByChatAsync(long chatId, CancellationToken ct = default)
        => _context.TelegramLinks.FirstOrDefaultAsync(l => l.ChatId == chatId, ct);

    public async Task<IReadOnlyList<CompanySuggestionState>> SuggestionStatesAsync(Guid ownerUserId, CancellationToken ct = default)
        => await _context.CompanySuggestionStates.AsNoTracking()
            .Where(s => s.OwnerUserId == ownerUserId).ToListAsync(ct);

    public Task<CompanySuggestionState?> GetSuggestionStateAsync(Guid ownerUserId, string key, CancellationToken ct = default)
        => _context.CompanySuggestionStates.FirstOrDefaultAsync(
            s => s.OwnerUserId == ownerUserId && s.SuggestionKey == key, ct);

    public async Task AddSuggestionStateAsync(CompanySuggestionState state, CancellationToken ct = default)
        => await _context.CompanySuggestionStates.AddAsync(state, ct);

    public async Task AddNotificationAsync(Notification notification, CancellationToken ct = default)
        => await _context.Notifications.AddAsync(notification, ct);

    public async Task SaveChangesAsync(CancellationToken ct = default)
        => await _context.SaveChangesAsync(ct);
}
