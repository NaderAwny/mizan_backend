using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Mizan.Application.DTOs.Team;
using Mizan.Application.Interfaces;

namespace Mizan.API.Controllers;

/// <summary>
/// قناة تذكير عملاء وكيل التحصيل (تيليجرام + إيميل) — كلها محمية بـ JWT.
/// البوت ما يبعتش برقم التليفون لوحده: العميل يفتح لينك/QR الربط ويدوس
/// Start مرة واحدة، وبعدها بس (برقم مصري صحيح وموافقة فعالة) يتبعتله تذكير.
/// واتساب الرسمي/SMS/المكالمات مش دلوقتي — بعد أول دخل.
/// </summary>
[Authorize]
[ApiController]
[Route("api/team/collections/contacts")]
public class CollectionRemindersController : BaseController
{
    private readonly ICustomerReminderService _customerReminders;

    public CollectionRemindersController(ICustomerReminderService customerReminders)
    {
        _customerReminders = customerReminders;
    }

    /// <summary>
    /// POST /api/team/collections/contacts/{contactId}/telegram-link —
    /// لينك/QR ربط تيليجرام للعميل (deep link + payload للـ QR)، مرة واحدة وبانتهاء.
    /// </summary>
    [EnableRateLimiting("AssistantPolicy")]
    [HttpPost("{contactId:guid}/telegram-link")]
    public async Task<IActionResult> CreateCustomerLink(
        Guid contactId, CancellationToken cancellationToken)
    {
        var result = await _customerReminders.CreateCustomerLinkAsync(
            CurrentUserId, contactId, cancellationToken);
        return Success(result, "ابعت اللينك للعميل أو خليه يمسح الـ QR ويدوس Start في البوت.");
    }

    /// <summary>GET /api/team/collections/contacts/{contactId}/telegram-link — حالة الربط والموافقة والقنوات</summary>
    [EnableRateLimiting("GeneralPolicy")]
    [HttpGet("{contactId:guid}/telegram-link")]
    public async Task<IActionResult> GetCustomerLinkStatus(
        Guid contactId, CancellationToken cancellationToken)
    {
        var result = await _customerReminders.GetCustomerChannelStatusAsync(
            CurrentUserId, contactId, cancellationToken);
        return Success(result);
    }

    /// <summary>
    /// DELETE /api/team/collections/contacts/{contactId}/telegram-link —
    /// إلغاء ربط/موافقة العميل: بيوقف كل التذكيرات لحد ما يربط من جديد.
    /// </summary>
    [EnableRateLimiting("GeneralPolicy")]
    [HttpDelete("{contactId:guid}/telegram-link")]
    public async Task<IActionResult> RevokeCustomerLink(
        Guid contactId, CancellationToken cancellationToken)
    {
        var result = await _customerReminders.RevokeCustomerLinkAsync(
            CurrentUserId, contactId, cancellationToken);
        return Success(result, "اتلغى ربط العميل وموافقته — مفيش تذكيرات هتتبعتله لحد ما يربط من جديد.");
    }

    /// <summary>
    /// POST /api/team/collections/contacts/{contactId}/reminder/preview —
    /// معاينة تذكير تحصيل (تحققات + قناة + نص الرسالة) من غير إرسال ومن غير سجل.
    /// </summary>
    [EnableRateLimiting("GeneralPolicy")]
    [HttpPost("{contactId:guid}/reminder/preview")]
    public async Task<IActionResult> PreviewReminder(
        Guid contactId,
        [FromBody] ReminderDispatchRequest? request,
        CancellationToken cancellationToken)
    {
        var result = await _customerReminders.PreviewReminderAsync(
            CurrentUserId, contactId, request ?? new ReminderDispatchRequest(), cancellationToken);
        return Success(result);
    }

    /// <summary>
    /// POST /api/team/collections/contacts/{contactId}/reminder/send —
    /// إرسال تذكير تحصيل مع سجل لكل محاولة. وضع المساعد محتاج confirmed=true،
    /// والطيار الآلي بيبعت ضمن حدوده (تصعيد/مرة في اليوم محتاجين تأكيد برضه).
    /// </summary>
    [EnableRateLimiting("AssistantPolicy")]
    [HttpPost("{contactId:guid}/reminder/send")]
    public async Task<IActionResult> SendReminder(
        Guid contactId,
        [FromBody] SendReminderRequest? request,
        CancellationToken cancellationToken)
    {
        var result = await _customerReminders.SendReminderAsync(
            CurrentUserId, contactId, request ?? new SendReminderRequest(), cancellationToken);
        return Success(result, result.Summary);
    }

    /// <summary>GET /api/team/collections/contacts/{contactId}/reminder/logs?take=20 — سجل إرسال العميل</summary>
    [EnableRateLimiting("GeneralPolicy")]
    [HttpGet("{contactId:guid}/reminder/logs")]
    public async Task<IActionResult> GetReminderLogs(
        Guid contactId, [FromQuery] int take = 20, CancellationToken cancellationToken = default)
    {
        var result = await _customerReminders.GetReminderLogsAsync(
            CurrentUserId, contactId, take, cancellationToken);
        return Success(result);
    }
}
