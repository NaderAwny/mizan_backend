using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Company;
using Mizan.Application.Interfaces;

namespace Mizan.API.Controllers;

/// <summary>Telegram مساعد: حالة، كود ربط، وwebhook بسر اختياري من الإعدادات.</summary>
[Authorize]
[EnableRateLimiting("GeneralPolicy")]
[ApiController]
[ApiVersion("1.0")]
[Route("api/telegram")]
[Route("api/v{version:apiVersion}/telegram")]
public class TelegramController : BaseController
{
    private readonly ITelegramService _telegram;
    private readonly ITelegramSender _sender;
    private readonly TelegramOptions _options;

    public TelegramController(
        ITelegramService telegram,
        ITelegramSender sender,
        IOptions<TelegramOptions> options)
    {
        _telegram = telegram;
        _sender = sender;
        _options = options.Value;
    }

    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken ct)
        => Success(await _telegram.GetStatusAsync(CurrentUserId, ct));

    [HttpPost("link-code")]
    public async Task<IActionResult> LinkCode([FromBody] CreateTelegramLinkCodeRequest? request, CancellationToken ct)
        => Created(await _telegram.CreateLinkCodeAsync(CurrentUserId, request?.ContactId, ct),
            "كود الربط جاهز — امسح QR أو افتح الرابط ودوس Start");

    /// <summary>
    /// POST /api/telegram/webhook — إن ضُبط Telegram:WebhookSecret يُتحقق من
    /// ترويسة X-Telegram-Bot-Api-Secret-Token بمقارنة ثابتة الزمن.
    /// </summary>
    [AllowAnonymous]
    [EnableRateLimiting("PublicCardPolicy")]
    [HttpPost("webhook")]
    public async Task<IActionResult> Webhook([FromBody] JsonElement update, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(_options.WebhookSecret))
        {
            var provided = Request.Headers["X-Telegram-Bot-Api-Secret-Token"].FirstOrDefault() ?? string.Empty;
            var providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
            var configuredHash = SHA256.HashData(Encoding.UTF8.GetBytes(_options.WebhookSecret));
            if (!CryptographicOperations.FixedTimeEquals(providedHash, configuredHash))
                return Unauthorized(new { success = false, message = "غير مصرح" });
        }

        var reply = await _telegram.HandleWebhookAsync(update, ct);
        if (!string.IsNullOrWhiteSpace(reply) &&
            update.TryGetProperty("message", out var message) &&
            message.TryGetProperty("chat", out var chat) &&
            chat.TryGetProperty("id", out var chatIdElement) &&
            chatIdElement.TryGetInt64(out var chatId))
        {
            await _sender.SendAsync(chatId, reply, ct);
        }
        return Ok(new { ok = true });
    }
}
