using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Mizan.Application.DTOs.Company;
using Mizan.Application.Interfaces;

namespace Mizan.API.Controllers;

/// <summary>
/// كارت العميل: إنشاء رابط QR (بصلاحية صاحب المحل) + صفحة عامة محدودة بالتوكن.
/// </summary>
[Authorize]
[EnableRateLimiting("GeneralPolicy")]
[ApiController]
[ApiVersion("1.0")]
[Route("api/customer-card")]
[Route("api/v{version:apiVersion}/customer-card")]
public class CustomerCardController : BaseController
{
    private readonly ICustomerCardService _card;

    public CustomerCardController(ICustomerCardService card) => _card = card;

    [HttpPost("links")]
    public async Task<IActionResult> CreateLink([FromBody] CreateCustomerCardLinkRequest request, CancellationToken ct)
        => Created(await _card.CreateLinkAsync(CurrentUserId, request.ContactId, ct), "كارت العميل جاهز");

    [AllowAnonymous]
    [EnableRateLimiting("PublicCardPolicy")]
    [HttpGet("vapid-public-key")]
    public IActionResult VapidPublicKey() => Success(_card.GetVapidPublicKey());

    [AllowAnonymous]
    [EnableRateLimiting("PublicCardPolicy")]
    [HttpGet("{token}")]
    public async Task<IActionResult> GetCard(string token, CancellationToken ct)
        => Success(await _card.GetCardAsync(token, ct));

    [AllowAnonymous]
    [EnableRateLimiting("PublicCardPolicy")]
    [HttpPost("{token}/reply")]
    public async Task<IActionResult> Reply(string token, [FromBody] CustomerCardReplyRequest request, CancellationToken ct)
        => Success(new { message = await _card.ReplyAsync(token, request, ct) });

    [AllowAnonymous]
    [EnableRateLimiting("PublicCardPolicy")]
    [HttpPost("{token}/push-subscription")]
    public async Task<IActionResult> PushSubscription(string token, [FromBody] PushSubscriptionRequest request, CancellationToken ct)
    {
        await _card.SubscribePushAsync(token, request, ct);
        return Success(null, "اتفعّلت الإشعارات");
    }
}

/// <summary>صفحة كارت العميل PWA من wwwroot/customer-card.</summary>
[AllowAnonymous]
[ApiController]
[Route("customer-card")]
public class CustomerCardPageController : ControllerBase
{
    private readonly IWebHostEnvironment _environment;

    public CustomerCardPageController(IWebHostEnvironment environment) => _environment = environment;

    [HttpGet("{token}")]
    public IActionResult Page(string token) => ServeFile("index.html", "text/html; charset=utf-8");

    [HttpGet("manifest.webmanifest")]
    public IActionResult Manifest() => ServeFile("manifest.webmanifest", "application/manifest+json");

    [HttpGet("sw.js")]
    public IActionResult ServiceWorker() => ServeFile("sw.js", "text/javascript");

    [HttpGet("icon.svg")]
    public IActionResult Icon() => ServeFile("icon.svg", "image/svg+xml");

    private IActionResult ServeFile(string name, string contentType)
    {
        var root = _environment.WebRootPath ?? Path.Combine(_environment.ContentRootPath, "wwwroot");
        var path = Path.Combine(root, "customer-card", name);
        if (!System.IO.File.Exists(path))
            return NotFound(new { success = false, message = "صفحة الكارت غير متاحة" });
        return PhysicalFile(path, contentType);
    }
}
