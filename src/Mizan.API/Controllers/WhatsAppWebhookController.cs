using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.WhatsApp;
using Mizan.Application.Helpers;
using Mizan.Application.Interfaces;

namespace Mizan.API.Controllers;

/// <summary>
/// Webhook WhatsApp Cloud API الرسمي (Sprint 4).
/// GET للتحقق عند ربط Meta، وPOST لحالات التسليم وردود العملاء.
/// المسار ثابت: /api/whatsapp/webhook — يُدخل في إعدادات تطبيق Meta عند التفعيل فقط.
/// </summary>
[AllowAnonymous]
[EnableRateLimiting("GeneralPolicy")]
[ApiController]
[ApiVersion("1.0")]
[Route("api/whatsapp/webhook")]
public class WhatsAppWebhookController : ControllerBase
{
    private readonly IWhatsAppWebhookService _webhookService;
    private readonly WhatsAppApiOptions _options;
    private readonly ILogger<WhatsAppWebhookController> _logger;

    public WhatsAppWebhookController(
        IWhatsAppWebhookService webhookService,
        IOptions<WhatsAppApiOptions> options,
        ILogger<WhatsAppWebhookController> logger)
    {
        _webhookService = webhookService;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>GET /api/whatsapp/webhook — تحقق Meta (hub.mode / hub.verify_token / hub.challenge)</summary>
    [HttpGet]
    public IActionResult Verify(
        [FromQuery(Name = "hub.mode")] string? mode,
        [FromQuery(Name = "hub.verify_token")] string? verifyToken,
        [FromQuery(Name = "hub.challenge")] string? challenge)
    {
        if (mode == "subscribe"
            && WhatsAppWebhookSignature.VerifyTokenMatches(verifyToken, _options.VerifyToken)
            && !string.IsNullOrWhiteSpace(challenge))
        {
            return Content(challenge, "text/plain");
        }

        _logger.LogWarning("WhatsApp webhook verification failed.");
        return Unauthorized();
    }

    /// <summary>POST /api/whatsapp/webhook — حالات تسليم وردود عملاء، مع تحقق توقيع AppSecret لو مضبوط</summary>
    [HttpPost]
    public async Task<IActionResult> Receive(CancellationToken cancellationToken)
    {
        string rawBody;
        using (var reader = new StreamReader(Request.Body))
        {
            rawBody = await reader.ReadToEndAsync(cancellationToken);
        }

        var signature = Request.Headers["X-Hub-Signature-256"].FirstOrDefault();
        if (!WhatsAppWebhookSignature.IsValid(rawBody, signature, _options.AppSecret))
        {
            _logger.LogWarning("WhatsApp webhook signature verification failed.");
            return Unauthorized();
        }

        if (string.IsNullOrWhiteSpace(_options.AppSecret))
        {
            _logger.LogWarning(
                "WhatsApp webhook received without AppSecret configured; set WhatsAppApi__AppSecret before enabling.");
        }

        await _webhookService.HandleAsync(rawBody, cancellationToken);

        // Meta تتوقع 200 سريعاً حتى لا تعيد الإرسال وتكرر المعالجة.
        return Ok();
    }
}
