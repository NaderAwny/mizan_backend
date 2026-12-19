using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Telegram;
using Mizan.Application.Interfaces;

namespace Mizan.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class TelegramController : BaseController
{
    private readonly ITelegramService _telegramService;
    private readonly TelegramOptions _options;

    public TelegramController(ITelegramService telegramService, IOptions<TelegramOptions> options)
    {
        _telegramService = telegramService;
        _options = options.Value;
    }

    /// <summary>POST /api/telegram/link-code — كود ربط مؤقت (محمي، وتيليجرام لازم يكون مفعّل)</summary>
    [Authorize]
    [EnableRateLimiting("AssistantPolicy")]
    [HttpPost("link-code")]
    public async Task<IActionResult> CreateLinkCode(CancellationToken cancellationToken)
    {
        var result = await _telegramService.CreateLinkCodeAsync(CurrentUserId, cancellationToken);
        return Success(result, "ابعت الكود للبوت في تيليجرام عشان تربط حسابك.");
    }

    /// <summary>POST /api/telegram/approvals — طلب موافقة يتبعت للبوت بأزرار موافقة/رفض (محمي)</summary>
    [Authorize]
    [EnableRateLimiting("AssistantPolicy")]
    [HttpPost("approvals")]
    public async Task<IActionResult> CreateApproval(
        [FromBody] CreateAgentApprovalRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _telegramService.CreateApprovalAsync(CurrentUserId, request, cancellationToken);
        return Created(result, result.SentToTelegram
            ? "اتبعت طلب الموافقة لتيليجرام."
            : "اتسجل طلب الموافقة، بس تيليجرام مش مفعّل أو الحساب مش مربوط فماتبعتش.");
    }

    /// <summary>
    /// POST /api/telegram/webhook — استقبال updates من تيليجرام (من غير JWT).
    /// لو WebhookSecret مضبوط لازم header X-Telegram-Bot-Api-Secret-Token يطابقه.
    /// </summary>
    [EnableRateLimiting("GeneralPolicy")]
    [HttpPost("webhook")]
    public async Task<IActionResult> Webhook(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(_options.WebhookSecret))
        {
            var provided = Request.Headers["X-Telegram-Bot-Api-Secret-Token"].ToString();
            if (!FixedTimeEquals(provided, _options.WebhookSecret))
                return Unauthorized(new { success = false, message = "سر الـ webhook غلط." });
        }

        using var reader = new StreamReader(Request.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync(cancellationToken);

        var result = await _telegramService.HandleWebhookAsync(body, cancellationToken);
        return Success(result, result.Handled ? null : "تيليجرام مش مفعّل على السيرفر.");
    }

    private static bool FixedTimeEquals(string provided, string expected)
    {
        var providedBytes = Encoding.UTF8.GetBytes(provided ?? string.Empty);
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        return providedBytes.Length == expectedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes);
    }
}
