using System.Text.Json;

namespace Mizan.Application.DTOs.CompanyFlow;

public class SaveCompanyFlowRequest
{
    public string? Name { get; set; }
    public bool Enabled { get; set; }

    /// <summary>تعريف الفلو ككائن JSON: { nodes: [...], edges: [...] }</summary>
    public JsonElement? Definition { get; set; }

    /// <summary>أو التعريف كنص JSON (الموبايل يرسل الاثنين؛ يكفي واحد).</summary>
    public string? DefinitionJson { get; set; }
}

public class CompanyFlowDto
{
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public JsonElement Definition { get; set; }
    public string DefinitionJson { get; set; } = "{}";
    public DateTime UpdatedAt { get; set; }
}

public class CompanyFlowDryRunRecipientDto
{
    public string CustomerName { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string DueDate { get; set; } = string.Empty;
    public int DaysOverdue { get; set; }
    public bool HasPhone { get; set; }
    public bool HasEmail { get; set; }
}

public class CompanyFlowDryRunResultDto
{
    /// <summary>دائمًا false في التجربة الجافة: لم يُرسل شيء.</summary>
    public bool Sent { get; set; }
    public string SampleMessage { get; set; } = string.Empty;
    public List<CompanyFlowDryRunRecipientDto> Recipients { get; set; } = new();
}
