using System.ComponentModel.DataAnnotations;

namespace Mizan.Application.DTOs.Assistant;

public class AssistantCommandRequest
{
    public Guid? SessionId { get; set; }

    [Required(ErrorMessage = "نص الأمر مطلوب")]
    [MaxLength(500, ErrorMessage = "يجب ألا يتجاوز طول النص 500 حرف")]
    public string Text { get; set; } = string.Empty;
}
