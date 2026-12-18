namespace Mizan.Application.DTOs.Contacts;

/// <summary>PATCH /api/contacts/{id}/whatsapp-opt-in — موافقة العميل على رسايل واتساب التلقائية</summary>
public class UpdateWhatsAppOptInRequest
{
    public bool OptIn { get; set; }
}
