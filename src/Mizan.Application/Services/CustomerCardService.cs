using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Company;
using Mizan.Application.Interfaces;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Exceptions;
using Mizan.Core.Interfaces;
using Mizan.Core.Time;

namespace Mizan.Application.Services;

/// <summary>
/// كارت العميل: رابط QR مرة واحدة، توكن آمن hashed بانتهاء وإلغاء،
/// صفحة عامة محدودة البيانات، ردود، واشتراك Web Push بموافقة العميل.
/// ملحوظة iPhone: إشعارات الويب تعمل فقط بعد «إضافة إلى الشاشة الرئيسية» (iOS 16.4+).
/// </summary>
public class CustomerCardService : ICustomerCardService
{
    private readonly ICompanyRepository _repo;
    private readonly CompanyReplyHandler _replyHandler;
    private readonly CompanyOptions _options;
    private readonly WebPushOptions _webPush;

    public CustomerCardService(
        ICompanyRepository repo,
        CompanyReplyHandler replyHandler,
        IOptions<CompanyOptions> options,
        IOptions<WebPushOptions> webPush)
    {
        _repo = repo;
        _replyHandler = replyHandler;
        _options = options.Value;
        _webPush = webPush.Value;
    }

    public async Task<CustomerCardLinkDto> CreateLinkAsync(Guid ownerUserId, Guid contactId, CancellationToken ct = default)
    {
        var contact = await _repo.GetContactAsync(ownerUserId, contactId, ct)
            ?? throw new NotFoundException("العميل غير موجود");

        // إلغاء الروابط القديمة لنفس العميل: رابط واحد فعال.
        foreach (var old in await _repo.ActiveCardLinksForContactAsync(ownerUserId, contactId, ct))
            old.Revoke();

        var token = CompanyTokenHelper.NewToken();
        var days = Math.Clamp(_options.CustomerCardLinkDays, 1, 365);
        var expires = DateTime.UtcNow.AddDays(days);
        await _repo.AddCardLinkAsync(CustomerCardLink.Create(
            ownerUserId, contact.Id, CompanyTokenHelper.Hash(token), expires), ct);
        await _repo.AddActivityAsync(CompanyActivity.Create(ownerUserId, "customer_card_created",
            "عملت كارت عميل", $"كارت {contact.Name} جاهز للمسح بـ QR مرة واحدة.", contact.Id), ct);
        await _repo.SaveChangesAsync(ct);

        var baseUrl = (_options.PublicBaseUrl ?? string.Empty).TrimEnd('/');
        var url = string.IsNullOrWhiteSpace(baseUrl)
            ? $"/customer-card/{token}"
            : $"{baseUrl}/customer-card/{token}";
        return new CustomerCardLinkDto { Token = token, Url = url, QrPayload = url, ExpiresAt = expires };
    }

    public async Task<CustomerCardDto> GetCardAsync(string token, CancellationToken ct = default)
    {
        var (link, contact) = await ResolveAsync(token, ct);
        link.Touch();
        await _repo.SaveChangesAsync(ct);

        var shopName = await _repo.GetShopNameAsync(link.OwnerUserId, ct) ?? "ميزان";
        var installments = await _repo.GetContactInstallmentsAsync(link.OwnerUserId, contact.Id, ct);
        var unpaid = installments
            .Where(i => i.Status == InstallmentStatus.Pending || i.Status == InstallmentStatus.Overdue)
            .OrderBy(i => i.DueDate).ToList();
        var next = unpaid.FirstOrDefault();
        var todayLocal = EgyptTime.TodayLocal();

        var status = next == null ? "paid_all"
            : EgyptTime.ToLocalDate(next.DueDate) < todayLocal ? "overdue"
            : EgyptTime.ToLocalDate(next.DueDate) == todayLocal ? "due_today"
            : "upcoming";

        return new CustomerCardDto
        {
            ShopName = shopName,
            CustomerName = contact.Name,
            Amount = next?.Amount ?? 0m,
            DueDate = next == null ? null : EgyptTime.ToLocalDate(next.DueDate).ToString("yyyy-MM-dd"),
            Remaining = unpaid.Sum(i => i.Amount),
            PaidCount = installments.Count(i => i.Status == InstallmentStatus.Paid),
            TotalCount = installments.Count(i => i.Status != InstallmentStatus.Voided),
            Status = status,
            CanReply = link.OptedOutAt == null && next != null
        };
    }

    public async Task<string> ReplyAsync(string token, CustomerCardReplyRequest request, CancellationToken ct = default)
    {
        var (link, contact) = await ResolveAsync(token, ct);
        var reply = (string.IsNullOrWhiteSpace(request.Reply) ? request.Type ?? string.Empty : request.Reply).Trim().ToLowerInvariant();
        if (reply is not ("pay_tomorrow" or "paid" or "circumstance"))
            throw new DomainException("الرد لازم يكون pay_tomorrow أو paid أو circumstance");
        if (request.Note is { Length: > 500 })
            throw new DomainException("الملاحظة طويلة أكثر من اللازم");
        link.GiveConsent();
        return await _replyHandler.HandleAsync(link.OwnerUserId, contact, reply, request.Note, "كارت العميل", ct);
    }

    public async Task SubscribePushAsync(string token, PushSubscriptionRequest request, CancellationToken ct = default)
    {
        var (link, _) = await ResolveAsync(token, ct);
        if (string.IsNullOrWhiteSpace(request.Endpoint) || request.Endpoint.Length > 1000 ||
            !Uri.TryCreate(request.Endpoint, UriKind.Absolute, out var uri) || uri.Scheme != "https")
            throw new DomainException("رابط اشتراك الإشعارات غير صالح");
        if (string.IsNullOrWhiteSpace(request.P256dh) || request.P256dh.Length > 500 ||
            string.IsNullOrWhiteSpace(request.Auth) || request.Auth.Length > 500)
            throw new DomainException("بيانات اشتراك الإشعارات ناقصة");

        var existing = await _repo.GetPushSubscriptionAsync(link.Id, request.Endpoint, ct);
        if (existing == null)
        {
            await _repo.AddPushSubscriptionAsync(CustomerCardPushSubscription.Create(
                link.Id, request.Endpoint, request.P256dh, request.Auth), ct);
        }
        link.GiveConsent();
        await _repo.SaveChangesAsync(ct);
    }

    public VapidPublicKeyDto GetVapidPublicKey() => new()
    {
        PublicKey = _webPush.Configured ? _webPush.PublicKey : null,
        Configured = _webPush.Configured
    };

    private async Task<(CustomerCardLink Link, Contact Contact)> ResolveAsync(string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 200)
            throw new NotFoundException("الكارت غير موجود");
        var link = await _repo.GetCardLinkByHashAsync(CompanyTokenHelper.Hash(token.Trim()), ct);
        if (link == null || !link.IsUsable(DateTime.UtcNow))
            throw new NotFoundException("الكارت غير موجود أو انتهى");
        var contact = await _repo.GetContactAsync(link.OwnerUserId, link.ContactId, ct)
            ?? throw new NotFoundException("الكارت غير موجود");
        return (link, contact);
    }
}
