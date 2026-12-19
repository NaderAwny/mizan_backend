using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Mizan.Application.DTOs.Company;
using Mizan.Application.DTOs.CompanyFlow;
using Mizan.Application.Interfaces;

namespace Mizan.API.Controllers;

/// <summary>
/// فلو الشركة — مرحلة 1: حفظ/جلب الفلو وتجربة جافة فقط.
/// لا إرسال حقيقي ولا تسجيل فلوس هنا.
/// </summary>
[Authorize]
[EnableRateLimiting("GeneralPolicy")]
[ApiController]
[ApiVersion("1.0")]
[Route("api/company-flow")]
[Route("api/v{version:apiVersion}/company-flow")]
public class CompanyFlowController : BaseController
{
    private readonly ICompanyFlowService _companyFlowService;

    public CompanyFlowController(ICompanyFlowService companyFlowService)
    {
        _companyFlowService = companyFlowService;
    }

    /// <summary>GET /api/company-flow — فلو المستخدم الحالي أو 404 لو لسه ما حفظش</summary>
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        var flow = await _companyFlowService.GetFlowAsync(CurrentUserId, cancellationToken);
        if (flow == null)
            return NotFound(new { success = false, message = "لسه ما حفظتش فلو", data = (object?)null });

        return Success(flow);
    }

    /// <summary>PUT /api/company-flow — حفظ فلو المستخدم الحالي</summary>
    [HttpPut]
    public async Task<IActionResult> Save(
        [FromBody] SaveCompanyFlowRequest request,
        CancellationToken cancellationToken)
    {
        var flow = await _companyFlowService.SaveFlowAsync(CurrentUserId, request, cancellationToken);
        return Success(flow, "اتحفظ الفلو");
    }

    /// <summary>POST /api/company-flow/chat — شات تعديل الفلو (Gemini مقيد + fallback محلي)</summary>
    [HttpPost("chat")]
    public async Task<IActionResult> Chat(
        [FromBody] CompanyFlowChatRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _companyFlowService.ChatAsync(CurrentUserId, request, cancellationToken);
        return Success(result);
    }

    /// <summary>POST /api/company-flow/dry-run — تجربة جافة: مين كان هيتبعت له، من غير إرسال</summary>
    [HttpPost("dry-run")]
    public async Task<IActionResult> DryRun(CancellationToken cancellationToken)
    {
        var result = await _companyFlowService.DryRunAsync(CurrentUserId, cancellationToken);
        return Success(result, "تجربة جافة — لم يُرسل شيء");
    }
}
