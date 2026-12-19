using System.Globalization;
using System.Text.Json;

namespace Mizan.Application.DTOs.Assistant;

/// <summary>نتيجة تخطيط Gemini: أدوات قراءة يتم تنفيذها، أو إجراء (كتابة/متابعة) يمشي على المسار القديم، أو نص مباشر.</summary>
public class AssistantPlan
{
    public List<ToolCall> Tools { get; set; } = new();

    /// <summary>أول إجراء كتابة (للتوافق مع المسار القديم).</summary>
    public ParsedCommand? Action { get; set; }

    /// <summary>
    /// كل إجراءات الكتابة بالترتيب اللي Gemini طلبها (سلسلة مهام المدير).
    /// لو فاضية بنرجع لـ Action لوحده.
    /// </summary>
    public List<ParsedCommand> Actions { get; set; } = new();

    public string? Say { get; set; }

    /// <summary>الإجراءات الفعلية بالترتيب، من Actions أو Action.</summary>
    public List<ParsedCommand> EffectiveActions() =>
        Actions.Count > 0
            ? Actions
            : Action != null
                ? new List<ParsedCommand> { Action }
                : new List<ParsedCommand>();

    /// <summary>
    /// كل عناصر الخطة (قراءة وكتابة) بترتيب وصولها من Gemini، عشان السلسلة
    /// تتنفذ بنفس ترتيب كلام صاحب المحل. فاضية في المسارات القديمة/الاختبارات.
    /// </summary>
    public List<PlanItem> OrderedItems { get; set; } = new();
}

/// <summary>عنصر واحد في خطة المدير: يا أداة قراءة يا إجراء كتابة.</summary>
public class PlanItem
{
    public ToolCall? Tool { get; set; }
    public ParsedCommand? Action { get; set; }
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
