using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Mizan.Application.DTOs.Team;
using Mizan.Application.Interfaces;

namespace Mizan.API.Controllers;

[Authorize]
[EnableRateLimiting("GeneralPolicy")]
[ApiController]
[Route("api/[controller]")]
public class TeamController : BaseController
{
    private readonly ITeamService _teamService;

    public TeamController(ITeamService teamService)
    {
        _teamService = teamService;
    }

    /// <summary>GET /api/team/overview — الوكلاء الخمسة + تقرير صباحي + إثبات قيمة أسبوعي</summary>
    [HttpGet("overview")]
    public async Task<IActionResult> Overview(CancellationToken cancellationToken)
    {
        var overview = await _teamService.GetOverviewAsync(CurrentUserId, cancellationToken);
        return Success(overview);
    }

    /// <summary>GET /api/team/settings — وضع التشغيل وحدود صاحب المحل</summary>
    [HttpGet("settings")]
    public async Task<IActionResult> GetSettings(CancellationToken cancellationToken)
    {
        var settings = await _teamService.GetSettingsAsync(CurrentUserId, cancellationToken);
        return Success(settings);
    }

    /// <summary>PUT /api/team/settings — assistant/autopilot + أقصى تأجيل/خصم + قائمة منع التواصل</summary>
    [HttpPut("settings")]
    public async Task<IActionResult> UpdateSettings(
        [FromBody] UpdateAgentSettingsRequest request,
        CancellationToken cancellationToken)
    {
        var settings = await _teamService.UpdateSettingsAsync(CurrentUserId, request, cancellationToken);
        return Success(settings, "اتحفظت إعدادات الفريق.");
    }

    /// <summary>GET /api/team/collections — متأخرين بمراحل تصعيد ورسائل جاهزة ووعود (من غير إرسال خارجي)</summary>
    [HttpGet("collections")]
    public async Task<IActionResult> Collections(CancellationToken cancellationToken)
    {
        var collections = await _teamService.GetCollectionsAsync(CurrentUserId, cancellationToken);
        return Success(collections);
    }

    /// <summary>POST /api/team/collections/promises — تسجيل وعد سداد</summary>
    [HttpPost("collections/promises")]
    public async Task<IActionResult> CreatePromise(
        [FromBody] CreateCollectionPromiseRequest request,
        CancellationToken cancellationToken)
    {
        var promise = await _teamService.CreatePromiseAsync(CurrentUserId, request, cancellationToken);
        return Created(promise, "اتسجل وعد السداد.");
    }

    /// <summary>PUT /api/team/collections/promises/{id}/status — تحديث حالة وعد</summary>
    [HttpPut("collections/promises/{id:guid}/status")]
    public async Task<IActionResult> UpdatePromiseStatus(
        Guid id,
        [FromBody] UpdateCollectionPromiseStatusRequest request,
        CancellationToken cancellationToken)
    {
        var promise = await _teamService.UpdatePromiseStatusAsync(
            CurrentUserId, id, request?.Status ?? string.Empty, cancellationToken);
        return Success(promise, "اتحدثت حالة الوعد.");
    }
}
