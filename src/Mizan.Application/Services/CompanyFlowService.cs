using System.Text.Json;
using Mizan.Application.DTOs.CompanyFlow;
using Mizan.Application.Interfaces;
using Mizan.Core.Entities;
using Mizan.Core.Exceptions;
using Mizan.Core.Interfaces;

namespace Mizan.Application.Services;

/// <summary>
/// تنفيذ فلو الشركة — مرحلة 1.
/// الحارس هنا تحقق صارم من تعريف الفلو قبل الحفظ: أنواع خطوات مسموحة فقط،
/// حدود عدد وحجم، وروابط بين خطوات موجودة فعلًا.
/// التجربة الجافة قراءة فقط: Sent دائمًا false.
/// </summary>
public class CompanyFlowService : ICompanyFlowService
{
    private const int MaxDefinitionLength = 64 * 1024;
    private const int MaxNodes = 60;
    private const int MaxEdges = 120;
    private const int MaxNameLength = 120;

    private static readonly HashSet<string> AllowedNodeTypes = new()
    {
        "trigger_overdue",
        "customer_card",
        "telegram",
        "gemini_reply",
        "owner_approval",
        "wait_followup",
        "gmail_notify"
    };

    private readonly ICompanyFlowRepository _repository;

    public CompanyFlowService(ICompanyFlowRepository repository)
    {
        _repository = repository;
    }

    public async Task<CompanyFlowDto?> GetFlowAsync(
        Guid ownerUserId,
        CancellationToken cancellationToken = default)
    {
        var flow = await _repository.GetByOwnerAsync(ownerUserId, cancellationToken);
        return flow == null ? null : ToDto(flow);
    }

    public async Task<CompanyFlowDto> SaveFlowAsync(
        Guid ownerUserId,
        SaveCompanyFlowRequest request,
        CancellationToken cancellationToken = default)
    {
        var name = string.IsNullOrWhiteSpace(request.Name) ? "حصّل فلوسي" : request.Name.Trim();
        if (name.Length > MaxNameLength)
            throw new DomainException("اسم الفلو طويل أكثر من اللازم");

        var definitionJson = ExtractDefinitionJson(request);
        ValidateDefinition(definitionJson);

        var existing = await _repository.GetByOwnerAsync(ownerUserId, cancellationToken);
        if (existing == null)
        {
            existing = CompanyFlow.Create(ownerUserId, name, request.Enabled, definitionJson);
            await _repository.AddAsync(existing, cancellationToken);
        }
        else
        {
            existing.Update(name, request.Enabled, definitionJson);
        }

        await _repository.SaveChangesAsync(cancellationToken);
        return ToDto(existing);
    }

    public async Task<CompanyFlowDryRunResultDto> DryRunAsync(
        Guid ownerUserId,
        CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var rows = await _repository.GetOverdueInstallmentsAsync(ownerUserId, now, cancellationToken);

        var recipients = rows.Select(r => new CompanyFlowDryRunRecipientDto
        {
            CustomerName = r.CustomerName,
            Amount = r.Amount,
            DueDate = r.DueDate.ToString("yyyy-MM-dd"),
            DaysOverdue = Math.Max(0, (now.Date - r.DueDate.Date).Days),
            HasPhone = !string.IsNullOrWhiteSpace(r.PhoneNumber),
            HasEmail = !string.IsNullOrWhiteSpace(r.ContactEmail)
        }).ToList();

        var sample = recipients.Count == 0
            ? string.Empty
            : $"أهلًا {recipients[0].CustomerName}، بنفكرك إن قسطك {recipients[0].Amount:0.##} جنيه " +
              $"كان ميعاده {recipients[0].DueDate}. تقدر تدفع بكرة ولا عندك ظرف؟ رد علينا بدوسة واحدة.";

        return new CompanyFlowDryRunResultDto
        {
            Sent = false,
            SampleMessage = sample,
            Recipients = recipients
        };
    }

    private static string ExtractDefinitionJson(SaveCompanyFlowRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.DefinitionJson))
            return request.DefinitionJson;

        if (request.Definition.HasValue &&
            request.Definition.Value.ValueKind == JsonValueKind.Object)
            return request.Definition.Value.GetRawText();

        throw new DomainException("تعريف الفلو ناقص");
    }

    /// <summary>تحقق صارم من تعريف الفلو. يرمي DomainException عند أي خلل.</summary>
    public static void ValidateDefinition(string definitionJson)
    {
        if (string.IsNullOrWhiteSpace(definitionJson) || definitionJson.Length > MaxDefinitionLength)
            throw new DomainException("تعريف الفلو فارغ أو أكبر من الحد المسموح");

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(definitionJson);
        }
        catch (JsonException)
        {
            throw new DomainException("تعريف الفلو ليس JSON صالحًا");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("nodes", out var nodes) ||
                nodes.ValueKind != JsonValueKind.Array)
                throw new DomainException("تعريف الفلو لازم يحتوي على خطوات");

            if (nodes.GetArrayLength() == 0 || nodes.GetArrayLength() > MaxNodes)
                throw new DomainException("عدد خطوات الفلو غير مسموح");

            var ids = new HashSet<string>();
            foreach (var node in nodes.EnumerateArray())
            {
                if (node.ValueKind != JsonValueKind.Object ||
                    !node.TryGetProperty("id", out var idElement) ||
                    idElement.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(idElement.GetString()) ||
                    !node.TryGetProperty("type", out var typeElement) ||
                    typeElement.ValueKind != JsonValueKind.String)
                    throw new DomainException("خطوة في الفلو ناقصة البيانات");

                if (!ids.Add(idElement.GetString()!))
                    throw new DomainException("فيه خطوتين بنفس المعرف في الفلو");

                if (!AllowedNodeTypes.Contains(typeElement.GetString() ?? string.Empty))
                    throw new DomainException("نوع خطوة غير مسموح في الفلو");
            }

            if (root.TryGetProperty("edges", out var edges) &&
                edges.ValueKind == JsonValueKind.Array)
            {
                if (edges.GetArrayLength() > MaxEdges)
                    throw new DomainException("عدد روابط الفلو غير مسموح");

                foreach (var edge in edges.EnumerateArray())
                {
                    var from = GetStringProperty(edge, "from") ?? GetStringProperty(edge, "fromId");
                    var to = GetStringProperty(edge, "to") ?? GetStringProperty(edge, "toId");
                    if (from == null || to == null || !ids.Contains(from) || !ids.Contains(to))
                        throw new DomainException("فيه رابط في الفلو بيشاور على خطوة مش موجودة");
                }
            }
        }
    }

    private static string? GetStringProperty(JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object &&
               element.TryGetProperty(name, out var value) &&
               value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static CompanyFlowDto ToDto(CompanyFlow flow)
    {
        using var document = JsonDocument.Parse(flow.DefinitionJson);
        return new CompanyFlowDto
        {
            Name = flow.Name,
            Enabled = flow.Enabled,
            Definition = document.RootElement.Clone(),
            DefinitionJson = flow.DefinitionJson,
            UpdatedAt = flow.UpdatedAt
        };
    }
}
