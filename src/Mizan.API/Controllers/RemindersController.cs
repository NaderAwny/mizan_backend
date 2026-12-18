using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Reminders;
using Mizan.Application.DTOs.WhatsApp;
using Mizan.Application.Interfaces;

namespace Mizan.API.Controllers;

[Authorize]
[EnableRateLimiting("GeneralPolicy")]
[ApiController]
[Route("api/[controller]")]
public class RemindersController : BaseController
{
    private readonly IReminderQueueService _reminderQueueService;
    private readonly WhatsAppApiOptions _whatsAppApiOptions;

    public RemindersController(
        IReminderQueueService reminderQueueService,
        IOptions<WhatsAppApiOptions> whatsAppApiOptions)
    {
        _reminderQueueService = reminderQueueService;
        _whatsAppApiOptions = whatsAppApiOptions.Value;
    }

    /// <summary>GET /api/reminders/settings — حالة قنوات التذكير (من غير أي أسرار)</summary>
    [HttpGet("settings")]
    public IActionResult GetSettings()
    {
        bool configured = _whatsAppApiOptions.IsConfigured;
        return Success(new ReminderSettingsResponse
        {
            WhatsAppApiConfigured = configured,
            AutoSendEnabled = configured,
            ManualSendEnabled = true
        });
    }

    /// <summary>GET /api/reminders/queue/today — قائمة تذكيرات واتساب الجاهزة للإرسال النهاردة (تتولد تلقائياً من غير تكرار)</summary>
    [HttpGet("queue/today")]
    public async Task<IActionResult> GetTodayQueue(CancellationToken cancellationToken)
    {
        var response = await _reminderQueueService.GetTodayQueueAsync(CurrentUserId, cancellationToken);
        return Success(response);
    }

    /// <summary>POST /api/reminders/{id}/mark-sent — تسجيل إن صاحب المحل بعت رسالة الواتساب فعلاً</summary>
    [HttpPost("{id:guid}/mark-sent")]
    public async Task<IActionResult> MarkSent(Guid id, CancellationToken cancellationToken)
    {
        var response = await _reminderQueueService.MarkSentAsync(CurrentUserId, id, cancellationToken);
        return Success(response, "تم تسجيل إرسال التذكير بنجاح");
    }

    /// <summary>POST /api/reminders/{id}/skip — تخطي تذكير مع سبب اختياري</summary>
    [HttpPost("{id:guid}/skip")]
    public async Task<IActionResult> Skip(
        Guid id,
        [FromBody] SkipReminderRequest? request,
        CancellationToken cancellationToken)
    {
        var response = await _reminderQueueService.SkipAsync(CurrentUserId, id, request?.Reason, cancellationToken);
        return Success(response, "تم تخطي التذكير بنجاح");
    }
}
