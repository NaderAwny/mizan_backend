using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Mizan.Application.DTOs.Contacts;
using Mizan.Application.Interfaces;

namespace Mizan.API.Controllers;

[Authorize]
[EnableRateLimiting("GeneralPolicy")]
[ApiController]
[Route("api/[controller]")]
public class ContactsController : BaseController
{
    private readonly IContactService _contactService;

    public ContactsController(IContactService contactService)
    {
        _contactService = contactService;
    }

    /// <summary>POST /api/contacts — إنشاء طرف جديد</summary>
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateContactRequest request, CancellationToken cancellationToken)
    {
        var response = await _contactService.CreateAsync(CurrentUserId, request, cancellationToken);
        return Created(response, "تم إضافة الطرف بنجاح");
    }

    /// <summary>GET /api/contacts?page=1&amp;pageSize=20&amp;search= — قائمة الأطراف</summary>
    [HttpGet]
    public async Task<IActionResult> GetAll(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null,
        CancellationToken cancellationToken = default)
    {
        var response = await _contactService.GetPagedAsync(CurrentUserId, page, pageSize, search, cancellationToken);
        return Success(response);
    }

    /// <summary>GET /api/contacts/vip — قائمة العملاء المميزين (VIP Contacts)</summary>
    [HttpGet("vip")]
    public async Task<IActionResult> GetVipContacts(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var response = await _contactService.GetVipContactsAsync(CurrentUserId, page, pageSize, cancellationToken);
        return Success(response);
    }

    /// <summary>GET /api/contacts/{id} — طرف بالمعرف</summary>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var response = await _contactService.GetByIdAsync(CurrentUserId, id, cancellationToken);
        return Success(response);
    }

    /// <summary>GET /api/contacts/{id}/transactions — قائمة العمليات الخاصة بعميل معين</summary>
    [HttpGet("{id:guid}/transactions")]
    public async Task<IActionResult> GetTransactions(Guid id, CancellationToken cancellationToken)
    {
        var response = await _contactService.GetContactTransactionsAsync(CurrentUserId, id, cancellationToken);
        return Success(response);
    }

    /// <summary>PATCH /api/contacts/{id}/toggle-vip — تحديد أو إلغاء تمييز العميل (VIP Toggle)</summary>
    [HttpPatch("{id:guid}/toggle-vip")]
    public async Task<IActionResult> ToggleVip(Guid id, CancellationToken cancellationToken)
    {
        var response = await _contactService.ToggleVipAsync(CurrentUserId, id, cancellationToken);
        return Success(response, "تم تحديث حالة تمييز العميل بنجاح");
    }

    /// <summary>PATCH /api/contacts/{id}/whatsapp-opt-in — موافقة/إلغاء موافقة العميل على رسايل واتساب التلقائية</summary>
    [HttpPatch("{id:guid}/whatsapp-opt-in")]
    public async Task<IActionResult> SetWhatsAppOptIn(
        Guid id, [FromBody] UpdateWhatsAppOptInRequest request, CancellationToken cancellationToken)
    {
        var response = await _contactService.SetWhatsAppOptInAsync(
            CurrentUserId, id, request.OptIn, cancellationToken);
        return Success(response, "تم تحديث موافقة واتساب بنجاح");
    }

    /// <summary>PUT /api/contacts/{id} — تعديل طرف</summary>
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateContactRequest request, CancellationToken cancellationToken)
    {
        var response = await _contactService.UpdateAsync(CurrentUserId, id, request, cancellationToken);
        return Success(response, "تم تعديل الطرف بنجاح");
    }

    /// <summary>DELETE /api/contacts/{id} — حذف ناعم (soft delete)</summary>
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Deactivate(Guid id, CancellationToken cancellationToken)
    {
        await _contactService.DeactivateAsync(CurrentUserId, id, cancellationToken);
        return NoContent();
    }
}
