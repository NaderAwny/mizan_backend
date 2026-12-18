using Mizan.Application.DTOs.Contacts;

namespace Mizan.Application.Interfaces;

public interface IContactService
{
    Task<ContactResponse> CreateAsync(Guid ownerUserId, CreateContactRequest request, CancellationToken cancellationToken = default);
    Task<ContactResponse> UpdateAsync(Guid ownerUserId, Guid contactId, UpdateContactRequest request, CancellationToken cancellationToken = default);
    Task DeactivateAsync(Guid ownerUserId, Guid contactId, CancellationToken cancellationToken = default);
    Task<ContactResponse> GetByIdAsync(Guid ownerUserId, Guid contactId, CancellationToken cancellationToken = default);
    Task<PagedContactResponse> GetPagedAsync(Guid ownerUserId, int page, int pageSize, string? searchTerm, CancellationToken cancellationToken = default);

    // Feature 2: VIP Contact methods
    Task<ContactResponse> ToggleVipAsync(Guid ownerUserId, Guid contactId, CancellationToken cancellationToken = default);
    Task<WhatsAppOptInResponse> SetWhatsAppOptInAsync(Guid ownerUserId, Guid contactId, bool optIn, CancellationToken cancellationToken = default);
    Task<ContactTransactionsResponse> GetContactTransactionsAsync(Guid ownerUserId, Guid contactId, CancellationToken cancellationToken = default);
    Task<PagedContactResponse> GetVipContactsAsync(Guid ownerUserId, int page, int pageSize, CancellationToken cancellationToken = default);
}
