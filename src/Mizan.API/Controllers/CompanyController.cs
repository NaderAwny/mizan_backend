using System.Security.Cryptography;
using System.Text;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Mizan.Application.DTOs.Company;
using Mizan.Application.Interfaces;

namespace Mizan.API.Controllers;

/// <summary>شركة ميزان: لوحة، نشاط، موافقات، إيقاف/تشغيل، اقتراحات، قوالب، تحويلات، cron.</summary>
[Authorize]
[EnableRateLimiting("GeneralPolicy")]
[ApiController]
[ApiVersion("1.0")]
[Route("api/company")]
[Route("api/v{version:apiVersion}/company")]
public class CompanyController : BaseController
{
    private readonly ICompanyService _company;
    private readonly ICompanyEngine _engine;
    private readonly IConfiguration _configuration;

    public CompanyController(ICompanyService company, ICompanyEngine engine, IConfiguration configuration)
    {
        _company = company;
        _engine = engine;
        _configuration = configuration;
    }

    [HttpGet("dashboard")]
    public async Task<IActionResult> Dashboard(CancellationToken ct)
        => Success(await _company.GetDashboardAsync(CurrentUserId, ct));

    [HttpGet("activity")]
    public async Task<IActionResult> Activity([FromQuery] int take = 50, CancellationToken ct = default)
        => Success(await _company.GetActivityAsync(CurrentUserId, take, ct));

    [HttpGet("approvals")]
    public async Task<IActionResult> Approvals([FromQuery] string? status = null, CancellationToken ct = default)
        => Success(await _company.GetApprovalsAsync(CurrentUserId, status, ct));

    [HttpPost("approvals/{id:guid}/approve")]
    public async Task<IActionResult> Approve(Guid id, CancellationToken ct)
        => Success(await _company.ApproveAsync(CurrentUserId, id, ct), "اتسجلت بموافقتك");

    [HttpPost("approvals/{id:guid}/reject")]
    public async Task<IActionResult> Reject(Guid id, CancellationToken ct)
        => Success(await _company.RejectAsync(CurrentUserId, id, ct), "اترفض الطلب ولم يُسجَّل شيء");

    [HttpPost("stop-all")]
    public async Task<IActionResult> StopAll(CancellationToken ct)
        => Success(await _company.StopAllAsync(CurrentUserId, ct), "الشركة واقفة");

    [HttpPost("start")]
    public async Task<IActionResult> Start(CancellationToken ct)
        => Success(await _company.StartAsync(CurrentUserId, ct), "الشركة شغالة");

    [HttpGet("suggestions")]
    public async Task<IActionResult> Suggestions(CancellationToken ct)
        => Success(await _company.GetSuggestionsAsync(CurrentUserId, ct));

    [HttpPost("suggestions/{id}/accept")]
    public async Task<IActionResult> AcceptSuggestion(string id, CancellationToken ct)
        => Success(await _company.AcceptSuggestionAsync(CurrentUserId, id, ct), "اتعدل الفلو");

    [HttpPost("suggestions/{id}/dismiss")]
    public async Task<IActionResult> DismissSuggestion(string id, CancellationToken ct)
    {
        await _company.DismissSuggestionAsync(CurrentUserId, id, ct);
        return Success(null, "اتشال الاقتراح");
    }

    [HttpGet("templates")]
    public IActionResult Templates() => Success(_company.GetTemplates());

    [HttpPost("transfers")]
    public async Task<IActionResult> CreateTransfer([FromBody] CreateTransferRequest request, CancellationToken ct)
        => Created(await _company.CreateTransferAsync(CurrentUserId, request, ct),
            "اتسجل التحويل كطلب موافقة — لم تُسجَّل فلوس بعد");

    /// <summary>POST /api/company/run-cron — تشغيل محرك الشركة بمجدول خارجي، ترويسة X-Cron-Key.</summary>
    [AllowAnonymous]
    [HttpPost("run-cron")]
    public async Task<IActionResult> RunCron(CancellationToken ct)
    {
        var configuredKey = _configuration["CronApiKey"];
        var providedKey = Request.Headers["X-Cron-Key"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(configuredKey) || string.IsNullOrEmpty(providedKey) ||
            !FixedTimeEquals(providedKey, configuredKey))
            return Unauthorized(new { success = false, message = "غير مصرح" });

        var result = await _engine.RunAsync(ct);
        return Success(result, "اكتمل فحص الشركة");
    }

    private static bool FixedTimeEquals(string provided, string configured)
    {
        var providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
        var configuredHash = SHA256.HashData(Encoding.UTF8.GetBytes(configured));
        return CryptographicOperations.FixedTimeEquals(providedHash, configuredHash);
    }
}
