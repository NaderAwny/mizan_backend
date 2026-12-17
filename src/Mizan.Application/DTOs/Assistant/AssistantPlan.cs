using System.Globalization;
using System.Text.Json;

namespace Mizan.Application.DTOs.Assistant;

/// <summary>نتيجة تخطيط Gemini: أدوات قراءة يتم تنفيذها، أو إجراء (كتابة/متابعة) يمشي على المسار القديم، أو نص مباشر.</summary>
public class AssistantPlan
{
    public List<ToolCall> Tools { get; set; } = new();
    public ParsedCommand? Action { get; set; }
    public string? Say { get; set; }
}

public class ToolCall
{
    public string Name { get; set; } = string.Empty;
    public JsonElement Args { get; set; }

    public string? Str(string name)
    {
        if (Args.ValueKind != JsonValueKind.Object) return null;
        if (!Args.TryGetProperty(name, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }

    public int? Int(string name)
    {
        var s = Str(name);
        if (s != null && decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var d))
            return (int)d;
        return null;
    }

    public bool Bool(string name) =>
        string.Equals(Str(name), "true", StringComparison.OrdinalIgnoreCase);
}
