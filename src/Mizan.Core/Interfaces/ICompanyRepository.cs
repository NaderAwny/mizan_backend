using Mizan.Core.Entities;
using Mizan.Core.Enums;

namespace Mizan.Core.Interfaces;

public record CompanyInstallmentRow(
    Guid InstallmentId, Guid TransactionId, Guid? ContactId, string CustomerName,
    string? PhoneNumber, string? ContactEmail, decimal Amount, DateTime DueDate,
    InstallmentStatus Status, DateTime? PaidAt);

public record CompanyStatsRow(
    int OverdueCount, decimal OverdueAmount, int DueSoonCount, int MissingPhoneCount,
    int MissingEmailCount, int InactiveContactsCount, int ContactsCount,
    int CardLinksCount, int TelegramLinkedCount);

public interface ICompanyRepository
{
    Task<User?> GetOwnerAsync(Guid ownerUserId, CancellationToken ct = default);
    Task<string?> GetShopNameAsync(Guid ownerUserId, CancellationToken ct = default);
    Task<Contact?> GetContactAsync(Guid ownerUserId, Guid contactId, CancellationToken ct = default);
    Task<IReadOnlyList<CompanyInstallmentRow>> GetContactInstallmentsAsync(Guid ownerUserId, Guid contactId, CancellationToken ct = default);
    Task<CompanyInstallmentRow?> GetInstallmentAsync(Guid ownerUserId, Guid installmentId, CancellationToken ct = default);
    Task<Installment?> GetInstallmentEntityAsync(Guid installmentId, CancellationToken ct = default);
    Task<IReadOnlyList<CompanyInstallmentRow>> GetDueInstallmentsAsync(Guid ownerUserId, DateTime dueFrom, DateTime dueToExclusive, CancellationToken ct = default);
    Task<IReadOnlyList<CompanyFlow>> GetEnabledFlowsAsync(CancellationToken ct = default);
    Task<CompanyStatsRow> GetStatsAsync(Guid ownerUserId, DateTime nowUtc, CancellationToken ct = default);

    Task AddActivityAsync(CompanyActivity activity, CancellationToken ct = default);
    Task<IReadOnlyList<CompanyActivity>> ListActivityAsync(Guid ownerUserId, int take, CancellationToken ct = default);
    Task<CompanyActivity?> LastActivityAsync(Guid ownerUserId, CancellationToken ct = default);
    Task<bool> ActivityExistsAsync(Guid ownerUserId, string dedupeKey, CancellationToken ct = default);
    Task<int> CountMessagesAsync(Guid ownerUserId, Guid contactId, DateTime fromUtc, DateTime toUtc, CancellationToken ct = default);
    Task<CompanyActivity?> LastMessageToContactAsync(Guid ownerUserId, Guid contactId, CancellationToken ct = default);
    Task<bool> HasReplyAfterAsync(Guid ownerUserId, Guid contactId, DateTime afterUtc, CancellationToken ct = default);

    Task AddApprovalAsync(CompanyApproval approval, CancellationToken ct = default);
    Task<CompanyApproval?> GetApprovalAsync(Guid ownerUserId, Guid approvalId, CancellationToken ct = default);
    Task<IReadOnlyList<CompanyApproval>> ListApprovalsAsync(Guid ownerUserId, string? status, int take, CancellationToken ct = default);
    Task<int> PendingApprovalsCountAsync(Guid ownerUserId, CancellationToken ct = default);
    Task<(decimal Sum, int Count)> CollectedAsync(Guid ownerUserId, DateTime fromUtc, DateTime toUtc, CancellationToken ct = default);
    Task<CompanyApproval?> FindPendingApprovalAsync(Guid ownerUserId, Guid? contactId, Guid? installmentId, string type, CancellationToken ct = default);

    Task AddPromiseAsync(CustomerPromise promise, CancellationToken ct = default);
    Task<IReadOnlyList<CustomerPromise>> ActivePromisesAsync(Guid ownerUserId, CancellationToken ct = default);
    Task<int> PromisesOnDateCountAsync(Guid ownerUserId, DateTime localDate, CancellationToken ct = default);

    Task AddCardLinkAsync(CustomerCardLink link, CancellationToken ct = default);
    Task<CustomerCardLink?> GetCardLinkByHashAsync(string tokenHash, CancellationToken ct = default);
    Task<IReadOnlyList<CustomerCardLink>> ActiveCardLinksForContactAsync(Guid ownerUserId, Guid contactId, CancellationToken ct = default);
    Task AddPushSubscriptionAsync(CustomerCardPushSubscription sub, CancellationToken ct = default);
    Task<CustomerCardPushSubscription?> GetPushSubscriptionAsync(Guid linkId, string endpoint, CancellationToken ct = default);
    Task<IReadOnlyList<(CustomerCardLink Link, CustomerCardPushSubscription Sub)>> PushSubscriptionsForContactAsync(Guid ownerUserId, Guid contactId, CancellationToken ct = default);
    Task RemovePushSubscriptionAsync(CustomerCardPushSubscription sub, CancellationToken ct = default);

    Task AddTelegramLinkAsync(TelegramLink link, CancellationToken ct = default);
    Task<TelegramLink?> GetTelegramByCodeHashAsync(string codeHash, CancellationToken ct = default);
    Task<TelegramLink?> GetTelegramLinkAsync(Guid ownerUserId, Guid? contactId, CancellationToken ct = default);
    Task<TelegramLink?> GetTelegramByChatAsync(long chatId, CancellationToken ct = default);

    Task<IReadOnlyList<CompanySuggestionState>> SuggestionStatesAsync(Guid ownerUserId, CancellationToken ct = default);
    Task<CompanySuggestionState?> GetSuggestionStateAsync(Guid ownerUserId, string key, CancellationToken ct = default);
    Task AddSuggestionStateAsync(CompanySuggestionState state, CancellationToken ct = default);

    Task AddNotificationAsync(Notification notification, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
}
