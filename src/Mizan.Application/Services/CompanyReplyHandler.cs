using Mizan.Application.Interfaces;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Interfaces;
using Mizan.Core.Time;

namespace Mizan.Application.Services;

/// <summary>
/// معالجة رد العميل (كارت/Telegram): وعد، ادعاء دفع ينتظر موافقة صاحب المحل، ظرف، إيقاف.
/// «دفعت» لا تسجل فلوس أبدًا وحدها.
/// </summary>
public class CompanyReplyHandler
{
    private readonly ICompanyRepository _repo;
    private readonly IPushNotificationService? _push;

    public CompanyReplyHandler(ICompanyRepository repo, IPushNotificationService? push = null)
    {
        _repo = repo;
        _push = push;
    }

    public async Task<string> HandleAsync(
        Guid ownerUserId, Contact contact, string replyKind, string? note, string source,
        CancellationToken ct = default)
    {
        var installments = await _repo.GetContactInstallmentsAsync(ownerUserId, contact.Id, ct);
        var next = installments
            .Where(i => i.Status == InstallmentStatus.Pending || i.Status == InstallmentStatus.Overdue)
            .OrderBy(i => i.DueDate)
            .FirstOrDefault();
        var todayLocal = EgyptTime.TodayLocal();

        string ownerTitle, ownerMessage, customerReply;
        switch (replyKind)
        {
            case "pay_tomorrow":
            {
                var promised = todayLocal.AddDays(1);
                var existing = (await _repo.ActivePromisesAsync(ownerUserId, ct))
                    .FirstOrDefault(p => p.ContactId == contact.Id && p.PromisedDate.Date == promised.Date);
                if (existing == null)
                {
                    await _repo.AddPromiseAsync(CustomerPromise.Create(
                        ownerUserId, contact.Id, next?.InstallmentId, promised, source, note), ct);
                }
                ownerTitle = "وعد دفع بكرة";
                ownerMessage = $"{contact.Name} وعد يدفع بكرة{(next == null ? "" : $" ({next.Amount:0.##} جنيه)")} عن طريق {source}.";
                customerReply = "تمام، سجلنا وعدك لبكرة. شكرًا لردك.";
                break;
            }
            case "paid":
            {
                var amount = next?.Amount ?? 0m;
                var existing = await _repo.FindPendingApprovalAsync(
                    ownerUserId, contact.Id, next?.InstallmentId, "payment_claim", ct);
                if (existing == null)
                {
                    await _repo.AddApprovalAsync(CompanyApproval.Create(
                        ownerUserId, "payment_claim", amount, contact.Name,
                        contact.Id, next?.InstallmentId, source, contact.Name, null, note), ct);
                }
                ownerTitle = "عميل بيقول إنه دفع";
                ownerMessage = $"{contact.Name} قال إنه دفع{(next == null ? "" : $" {next.Amount:0.##} جنيه")} — راجع ووافق عشان يتسجل.";
                customerReply = "وصلنا ردك، وصاحب المحل هيراجع ويسجل الدفع. شكرًا.";
                break;
            }
            case "circumstance":
            {
                var promised = todayLocal.AddDays(3);
                await _repo.AddPromiseAsync(CustomerPromise.Create(
                    ownerUserId, contact.Id, next?.InstallmentId, promised, source,
                    string.IsNullOrWhiteSpace(note) ? "عنده ظرف" : note), ct);
                ownerTitle = "عميل عنده ظرف";
                ownerMessage = $"{contact.Name} قال عنده ظرف{(string.IsNullOrWhiteSpace(note) ? "" : $": {note}")}. هنهدى المتابعة 3 أيام.";
                customerReply = "ربنا ييسر لك. سجلنا إن عندك ظرف وهنهدى المتابعة شوية.";
                break;
            }
            case "opt_out":
            {
                ownerTitle = "عميل طلب إيقاف الرسائل";
                ownerMessage = $"{contact.Name} طلب إيقاف رسائل الشركة.";
                customerReply = "تمام، وقفنا رسائل الشركة. لو احتجت حاجة كلّم المحل مباشرة.";
                break;
            }
            default:
            {
                ownerTitle = "رد عميل محتاج نظرك";
                ownerMessage = $"{contact.Name} رد: {note ?? replyKind}";
                customerReply = "وصلنا ردك، شكرًا.";
                break;
            }
        }

        await _repo.AddActivityAsync(CompanyActivity.Create(ownerUserId, "customer_reply",
            ownerTitle, ownerMessage, contact.Id, next?.InstallmentId, next?.Amount), ct);
        await _repo.AddNotificationAsync(Notification.CreateCompanyAlert(
            ownerUserId, ownerTitle, ownerMessage, next?.TransactionId, next?.InstallmentId), ct);
        await _repo.SaveChangesAsync(ct);

        if (_push != null)
        {
            try
            {
                await _push.SendToUserAsync(ownerUserId,
                    new PushMessage(ownerTitle, ownerMessage,
                        new Dictionary<string, string> { ["type"] = "company" }), ct);
            }
            catch { /* إشعار التطبيق محفوظ */ }
        }

        return customerReply;
    }
}
