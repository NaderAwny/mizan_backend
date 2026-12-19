using System.Text.Json;
using Mizan.Application.DTOs.Company;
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
        "trigger_upcoming",
        "trigger_inactive",
        "weekly_summary",
        "customer_card",
        "telegram",
        "gemini_reply",
        "owner_approval",
        "wait_followup",
        "gmail_notify"
    };

    private readonly ICompanyFlowRepository _repository;
    private readonly IGeminiClient? _geminiClient;

    public CompanyFlowService(ICompanyFlowRepository repository, IGeminiClient? geminiClient = null)
    {
        _repository = repository;
        _geminiClient = geminiClient;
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


    public async Task<CompanyFlowChatResponse> ChatAsync(
        Guid ownerUserId,
        CompanyFlowChatRequest request,
        CancellationToken cancellationToken = default)
    {
        var message = (request.Message ?? string.Empty).Trim();
        if (message.Length == 0 || message.Length > 1000)
            throw new DomainException("اكتب طلبك للفلو في رسالة قصيرة");

        var currentJson = ExtractChatFlowJson(request);
        if (currentJson == null)
        {
            var saved = await _repository.GetByOwnerAsync(ownerUserId, cancellationToken);
            currentJson = saved?.DefinitionJson ?? CompanyFlowTemplates.BuildDefinitionJson("collect-overdue");
        }
        ValidateDefinition(currentJson);

        // Gemini الحالي مقيد: أنواع خطوات مسموحة فقط، JSON فقط، وتحقق صارم قبل القبول.
        if (_geminiClient != null)
        {
            var system =
                "أنت مساعد تعديل فلو شركة ميزان. رد بـ JSON فقط بالشكل " +
                "{\"reply\":\"نص عربي قصير\",\"explanation\":\"شرح عربي\",\"flow\":{\"nodes\":[...],\"edges\":[...]}}. " +
                "أنواع الخطوات المسموحة فقط: " + string.Join(", ", AllowedNodeTypes) + ". " +
                "كل خطوة: id وtype وx وy وtitle وdescription بالعربي. الروابط from/to لخطوات موجودة. " +
                "لا تخترع أنواعًا ولا ترسل رسائل ولا تسجل فلوس. عدّل الفلو الحالي بحسب طلب المستخدم فقط.";
            var user = "الفلو الحالي:\n" + currentJson + "\nطلب المستخدم: " + message;
            string? raw = null;
            try { raw = await _geminiClient.GenerateTextAsync(system, user, cancellationToken); }
            catch { raw = null; }

            var parsed = TryParseGeminiChat(raw);
            if (parsed != null)
            {
                ValidateDefinition(parsed.Value.FlowJson);
                return BuildChatResponse(parsed.Value.Reply, parsed.Value.FlowJson, parsed.Value.Explanation, usedGemini: true);
            }
        }

        var (newJson, reply, explanation) = CompanyFlowChatLogic.ApplyLocal(message, currentJson);
        ValidateDefinition(newJson);
        return BuildChatResponse(reply, newJson, explanation, usedGemini: false);
    }

    private static (string Reply, string FlowJson, string Explanation)? TryParseGeminiChat(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("flow", out var flow) || flow.ValueKind != JsonValueKind.Object) return null;
            var reply = root.TryGetProperty("reply", out var r) && r.ValueKind == JsonValueKind.String
                ? r.GetString() ?? string.Empty : string.Empty;
            var explanation = root.TryGetProperty("explanation", out var e) && e.ValueKind == JsonValueKind.String
                ? e.GetString() ?? string.Empty : string.Empty;
            if (reply.Length == 0 || reply.Length > 1000 || explanation.Length > 2000) return null;
            return (reply, flow.GetRawText(), explanation);
        }
        catch (JsonException) { return null; }
    }

    private static CompanyFlowChatResponse BuildChatResponse(string reply, string flowJson, string explanation, bool usedGemini)
    {
        using var doc = JsonDocument.Parse(flowJson);
        return new CompanyFlowChatResponse
        {
            Reply = reply,
            Flow = doc.RootElement.Clone(),
            Explanation = string.IsNullOrWhiteSpace(explanation)
                ? CompanyFlowChatLogic.Explain(CompanyFlowChatLogic.ParseRoot(flowJson))
                : explanation,
            UsedGemini = usedGemini
        };
    }

    private static string? ExtractChatFlowJson(CompanyFlowChatRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.FlowJson)) return request.FlowJson;
        if (request.Flow.HasValue && request.Flow.Value.ValueKind == JsonValueKind.Object)
            return request.Flow.Value.GetRawText();
        return null;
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

    public static CompanyFlowDto ToDto(CompanyFlow flow)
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
