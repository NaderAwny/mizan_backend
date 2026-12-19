using Mizan.Core.Entities;

namespace Mizan.Core.Interfaces;

/// <summary>
/// قنوات تذكير عملاء التحصيل: ربط تيليجرام بالموافقة، توكنات الـ deep link،
/// وسجل الإرسال. كل الاستعلامات مقيدة بصاحب المحل ما عدا بحث الـ chat_id
/// (الـ webhook ما يعرفش صاحب المحل قبل ما يلاقي الربط).
/// </summary>
public interface ICollectionReminderRepository
{
    Task<ContactTelegramLink?> GetCustomerLinkByContactAsync(
        Guid ownerUserId, Guid contactId, CancellationToken cancellationToken = default);

    /// <summary>كل روابط العملاء لمحادثة واحدة (STOP بيلغي موافقة المحادثة عند كل المحلات).</summary>
    Task<IReadOnlyList<ContactTelegramLink>> GetCustomerLinksByChatIdAsync(
        long chatId, CancellationToken cancellationToken = default);

    Task AddCustomerLinkAsync(ContactTelegramLink link, CancellationToken cancellationToken = default);
    void UpdateCustomerLink(ContactTelegramLink link);

    Task AddCustomerLinkTokenAsync(ContactTelegramLinkToken token, CancellationToken cancellationToken = default);
    Task<ContactTelegramLinkToken?> GetCustomerLinkTokenByHashAsync(
        string tokenHash, CancellationToken cancellationToken = default);

    /// <summary>توكنات لسه ما اتستخدمتش لعميل — بتتلغي لما يتولّد توكن أحدث.</summary>
    Task<IReadOnlyList<ContactTelegramLinkToken>> GetUnusedCustomerLinkTokensAsync(
        Guid ownerUserId, Guid contactId, CancellationToken cancellationToken = default);

    void UpdateCustomerLinkToken(ContactTelegramLinkToken token);

    Task AddReminderLogAsync(CollectionReminderLog log, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CollectionReminderLog>> GetReminderLogsAsync(
        Guid ownerUserId, Guid contactId, int take, CancellationToken cancellationToken = default);
}
