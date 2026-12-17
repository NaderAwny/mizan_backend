using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Mizan.Application.DTOs.Assistant;
using Mizan.Application.Interfaces;

namespace Mizan.API.Controllers;

[Authorize]
[EnableRateLimiting("AssistantPolicy")]
[ApiController]
[Route("api/[controller]")]
public class AssistantController : BaseController
{
    private readonly IAssistantService _assistantService;

    public AssistantController(IAssistantService assistantService)
    {
        _assistantService = assistantService;
    }

    /// <summary>POST /api/assistant/sessions — فتح جلسة جديدة للمساعد</summary>
    [HttpPost("sessions")]
    public async Task<IActionResult> StartSession(CancellationToken cancellationToken)
    {
        var session = await _assistantService.StartSessionAsync(CurrentUserId, cancellationToken);
        return Created(session, "تم إنشاء الجلسة بنجاح");
    }

    /// <summary>POST /api/assistant/command — إرسال أمر نصي للمساعد</summary>
    [HttpPost("command")]
    public async Task<IActionResult> ProcessCommand(
        [FromBody] AssistantCommandRequest request,
        CancellationToken cancellationToken)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Text))
            return BadRequest(new { statusCode = 400, message = "نص الأمر مطلوب" });

        if (request.Text.Length > 500)
            return BadRequest(new { statusCode = 400, message = "طول النص يتجاوز 500 حرف" });

        var response = await _assistantService.ProcessAsync(
            CurrentUserId, request.SessionId, request.Text.Trim(), cancellationToken);

        return Success(response);
    }

    /// <summary>POST /api/assistant/sessions/{sessionId}/actions/{actionId}/confirm — تأكيد عملية معلّقة</summary>
    [HttpPost("sessions/{sessionId:guid}/actions/{actionId:guid}/confirm")]
    public async Task<IActionResult> Confirm(
        Guid sessionId,
        Guid actionId,
        CancellationToken cancellationToken)
    {
        var response = await _assistantService.ConfirmAsync(CurrentUserId, sessionId, actionId, cancellationToken);
        return Success(response);
    }

    /// <summary>POST /api/assistant/sessions/{sessionId}/actions/{actionId}/cancel — إلغاء عملية معلّقة</summary>
    [HttpPost("sessions/{sessionId:guid}/actions/{actionId:guid}/cancel")]
    public async Task<IActionResult> Cancel(
        Guid sessionId,
        Guid actionId,
        CancellationToken cancellationToken)
    {
        var response = await _assistantService.CancelAsync(CurrentUserId, sessionId, actionId, cancellationToken);
        return Success(response);
    }

    /// <summary>DELETE /api/assistant/sessions/{sessionId} — إنهاء الجلسة ومسح السياق</summary>
    [HttpDelete("sessions/{sessionId:guid}")]
    public async Task<IActionResult> EndSession(
        Guid sessionId,
        CancellationToken cancellationToken)
    {
        await _assistantService.EndSessionAsync(CurrentUserId, sessionId, cancellationToken);
        return Success(null, "تم إنهاء الجلسة ومسح السياق بنجاح");
    }
}
