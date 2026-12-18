namespace Mizan.Application.DTOs.Contacts;

public class WhatsAppOptInResponse
{
    public Guid Id { get; set; }
    public bool WhatsAppOptIn { get; set; }
    public DateTime? WhatsAppOptInAt { get; set; }
}
