using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Mizan.Application.DTOs.ImportedPayments;
using Mizan.Application.Interfaces;

namespace Mizan.API.Controllers;

[Authorize]
[EnableRateLimiting("GeneralPolicy")]
[ApiController]
[Route("api/imported-payments")]
[Route("api/v{version:apiVersion}/imported-payments")]
public class ImportedPaymentsController : BaseController
{
    private readonly IImportedPaymentService _importedPaymentService;

    public ImportedPaymentsController(IImportedPaymentService importedPaymentService)
    {
        _importedPaymentService = importedPaymentService;
    }

    /// <summary>POST /api/imported-payments — تسجيل حدث دفع ملتقط من إشعار محفظة/بنك (التكرار بالمرجع يرجع الموجود)</summary>
    [HttpPost]
    public async Task<IActionResult> Create(
        [FromBody] CreateImportedPaymentRequest request,
        CancellationToken cancellationToken)
    {
        var response = await _importedPaymentService.CreateAsync(CurrentUserId, request, cancellationToken);
        return Success(response, "تم تسجيل العملية الواردة بنجاح");
    }

    /// <summary>GET /api/imported-payments?status=pending — قائمة العمليات الواردة مع اقتراح الربط</summary>
    [HttpGet]
    public async Task<IActionResult> GetList(
        [FromQuery] string? status = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        var response = await _importedPaymentService.GetListAsync(
            CurrentUserId, status, page, pageSize, cancellationToken);
        return Success(response);
    }

    /// <summary>POST /api/imported-payments/{id}/confirm — تأكيد وتسجيل العملية (ودفع القسط لو محدد)</summary>
    [HttpPost("{id:guid}/confirm")]
    public async Task<IActionResult> Confirm(
        Guid id,
        [FromBody] ConfirmImportedPaymentRequest? request,
        CancellationToken cancellationToken)
    {
        var response = await _importedPaymentService.ConfirmAsync(CurrentUserId, id, request, cancellationToken);
        return Success(response, "تم تأكيد العملية وتسجيلها بنجاح");
    }

    /// <summary>POST /api/imported-payments/{id}/ignore — تجاهل عملية واردة</summary>
    [HttpPost("{id:guid}/ignore")]
    public async Task<IActionResult> Ignore(Guid id, CancellationToken cancellationToken)
    {
        var response = await _importedPaymentService.IgnoreAsync(CurrentUserId, id, cancellationToken);
        return Success(response, "تم تجاهل العملية بنجاح");
    }
}
