using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Mizan.API.Services;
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
    private readonly IAssistantSpeechService _speechService;
    private readonly GeminiLiveProxy _liveProxy;

    public AssistantController(
        IAssistantService assistantService,
        IAssistantSpeechService speechService,
        GeminiLiveProxy liveProxy)
    {
        _assistantService = assistantService;
        _speechService = speechService;
        _liveProxy = liveProxy;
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

    /// <summary>
    /// POST /api/assistant/speak — نطق نص من السيرفر (Gemini TTS)، بيرجع WAV.
    /// حد 500 حرف وسقف يومي لكل مستخدم وكاش للنصوص المتكررة.
    /// </summary>
    [HttpPost("speak")]
    public async Task<IActionResult> Speak(
        [FromBody] SpeakRequest request,
        CancellationToken cancellationToken)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Text))
            return BadRequest(new { success = false, message = "النص المطلوب نطقه فاضي." });

        if (request.Text.Trim().Length > 500)
            return BadRequest(new { success = false, message = "النص أطول من الحد المسموح (500 حرف). قصّره وحاول تاني." });

        var wav = await _speechService.SpeakAsync(CurrentUserId, request.Text, cancellationToken);
        return File(wav, "audio/wav");
    }

    /// <summary>
    /// GET /api/assistant/live — بروكسي Gemini Live عبر WebSocket (أساس اختياري مقفل افتراضياً).
    /// المفتاح بيفضل على السيرفر؛ الموبايل بيبعت setup للموديل المسموح بس.
    /// </summary>
    [HttpGet("live")]
    public async Task<IActionResult> Live(CancellationToken cancellationToken)
    {
        if (!_liveProxy.IsEnabled)
        {
            return StatusCode(StatusCodes.Status501NotImplemented, new
            {
                success = false,
                message = "الصوت المباشر (Live) لسه مش مفعّل على السيرفر. استخدم النطق المتدفق جملة جملة من /api/assistant/speak."
            });
        }

        if (!HttpContext.WebSockets.IsWebSocketRequest)
            return BadRequest(new { success = false, message = "الطلب ده لازم يكون WebSocket." });

        _ = CurrentUserId; // التأكد من هوية صاحب المحل قبل فتح البروكسي
        using var socket = await HttpContext.WebSockets.AcceptWebSocketAsync();
        await _liveProxy.HandleAsync(socket, cancellationToken);
        return new EmptyResult();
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
