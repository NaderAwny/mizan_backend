namespace Mizan.Application.DTOs.VoiceNotes;

public class VoiceNoteSummaryResponseDto
{
    public decimal TotalSales { get; set; }
    public decimal TotalPurchases { get; set; }
    public decimal Net { get; set; }
    public int Count { get; set; }
    public string Period { get; set; } = string.Empty;
}
