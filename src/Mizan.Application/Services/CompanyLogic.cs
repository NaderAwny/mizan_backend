using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mizan.Core.Time;

namespace Mizan.Application.Services;

/// <summary>قوالب فلو جاهزة بأنواع خطوات مسموحة فقط.</summary>
public static class CompanyFlowTemplates
{
    public static readonly (string Id, string Name, string Description)[] All =
    {
        ("collect-overdue", "حصّل فلوسي", "متابعة الأقساط المتأخرة بكارت العميل وTelegram وموافقتك قبل تسجيل أي فلوس"),
        ("remind-before-due", "فكّر قبل الميعاد", "تذكير لطيف قبل ميعاد القسط بـ 3 أيام"),
        ("revive-inactive", "رجّع العملاء النايمين", "رسالة ودّية للعملاء اللي ما اشتروش من فترة"),
        ("weekly-summary", "ملخص أسبوعي", "ملخص لصاحب المحل كل أسبوع بالتحصيل والمتأخرات")
    };

    public static bool Exists(string id) => All.Any(t => t.Id == id);

    public static string BuildDefinitionJson(string templateId)
    {
        var (trigger, meta) = templateId switch
        {
            "remind-before-due" => ("before_due", 3),
            "revive-inactive" => ("inactive", 60),
            "weekly-summary" => ("weekly", 7),
            _ => ("overdue", 0)
        };

        var nodes = new JsonArray
        {
            Node("n1", "trigger_overdue", 700, 60, TriggerTitle(templateId), "الشركة تراقب الأقساط والعملاء"),
            Node("n2", "customer_card", 500, 60, "كارت العميل", "إشعار مجاني ورد بدوسة واحدة"),
            Node("n3", "telegram", 300, 60, "Telegram", "قناة مساعدة لمن ربط البوت"),
            Node("n4", "gemini_reply", 500, 220, "فهم الرد", "وعد أو دفع أو ظرف"),
            Node("n5", "owner_approval", 300, 220, "موافقتك", "لا فلوس تُسجَّل دون ضغطتك"),
            Node("n6", "wait_followup", 100, 220, "متابعة", "انتظار ومتابعة دون إزعاج")
        };
        if (templateId == "weekly-summary")
            nodes.Add(Node("n7", "gmail_notify", 100, 60, "إيميل الملخص", "ملخص أسبوعي لصاحب المحل"));

        var edges = new JsonArray
        {
            Edge("n1", "n2"), Edge("n2", "n3"), Edge("n3", "n4"), Edge("n4", "n5"), Edge("n5", "n6")
        };
        if (templateId == "weekly-summary") edges.Add(Edge("n1", "n7"));

        var root = new JsonObject
        {
            ["template"] = templateId,
            ["trigger"] = trigger,
            ["triggerDays"] = meta,
            ["nodes"] = nodes,
            ["edges"] = edges
        };
        return root.ToJsonString();
    }

    private static string TriggerTitle(string id) => id switch
    {
        "remind-before-due" => "قبل الميعاد",
        "revive-inactive" => "عميل نايم",
        "weekly-summary" => "كل أسبوع",
        _ => "قسط متأخر"
    };

    public static JsonObject Node(string id, string type, int x, int y, string title, string description)
        => new() { ["id"] = id, ["type"] = type, ["x"] = x, ["y"] = y, ["title"] = title, ["description"] = description };

    public static JsonObject Edge(string from, string to)
        => new() { ["from"] = from, ["to"] = to };
}

/// <summary>حارس قواعد الإرسال: ساعات مصر، حد يومي، إيقاف، موافقة، قناة مفعلة، بيانات ناقصة.</summary>
public static class CompanyGuardrails
{
    public record Decision(bool Allowed, string Reason);

    public static Decision Evaluate(
        DateTime nowUtc, int workStartHour, int workEndHour,
        bool optedOut, bool hasConsent, bool hasEnabledChannel,
        int messagesToday, int maxPerDay, bool missingData)
    {
        if (optedOut) return new(false, "العميل طلب الإيقاف");
        if (!hasConsent) return new(false, "لا توجد موافقة ربط من العميل");
        if (!hasEnabledChannel) return new(false, "لا توجد قناة مفعلة في الفلو");
        if (missingData) return new(false, "بيانات العميل ناقصة");
        var egyptHour = TimeZoneInfo.ConvertTimeFromUtc(
            DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), EgyptTime.Zone).Hour;
        if (egyptHour < workStartHour || egyptHour >= workEndHour)
            return new(false, "خارج ساعات الشغل في مصر");
        if (messagesToday >= Math.Max(1, maxPerDay))
            return new(false, "وصل لحد الرسائل اليومي");
        return new(true, "مسموح");
    }
}

/// <summary>فهم رد العميل نصيًا: وعد/دفع/ظرف/إيقاف.</summary>
public static class CustomerReplyClassifier
{
    public static string Classify(string? text)
    {
        var t = (text ?? string.Empty).Trim();
        if (t.Length == 0) return "unknown";
        if (ContainsAny(t, "ايقاف", "إيقاف", "وقف", "stop", "/stop", "مش عاوز رسايل", "لا ترسل"))
            return "opt_out";
        if (ContainsAny(t, "دفعت", "حولت", "حوّلت", "سددت", "تم الدفع", "paid"))
            return "paid";
        if (ContainsAny(t, "ظرف", "ظروف", "مش قادر", "صعب", "أجل", "اجل", "circumstance"))
            return "circumstance";
        if (ContainsAny(t, "بكرة", "بكره", "غدا", "غدًا", "هدفع", "هادفع", "وعد", "pay_tomorrow", "tomorrow"))
            return "pay_tomorrow";
        return "unknown";
    }

    private static bool ContainsAny(string text, params string[] needles)
        => needles.Any(n => text.Contains(n, StringComparison.OrdinalIgnoreCase));
}

public static class CompanyTokenHelper
{
    public static string NewToken(int bytes = 32)
        => Base64Url(RandomNumberGenerator.GetBytes(bytes));

    public static string NewCode()
    {
        // كود ربط قصير مقروء: 8 أحرف من أبجدية بلا التباس
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var bytes = RandomNumberGenerator.GetBytes(8);
        return new string(bytes.Select(b => alphabet[b % alphabet.Length]).ToArray());
    }

    public static string Hash(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    public static string Base64Url(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>
/// منطق شات الفلو المحلي (fallback عربي آمن) + أدوات تعديل تعريف الفلو.
/// لا يضيف إلا أنواع خطوات مسموحة، ويعيد التحقق الصارم بعد كل تعديل.
/// </summary>
public static class CompanyFlowChatLogic
{
    public static readonly Dictionary<string, (string Type, string Title, string Description)> Keywords = new()
    {
        ["كارت"] = ("customer_card", "كارت العميل", "إشعار مجاني ورد بدوسة واحدة"),
        ["تيليجرام"] = ("telegram", "Telegram", "قناة مساعدة لمن ربط البوت"),
        ["telegram"] = ("telegram", "Telegram", "قناة مساعدة لمن ربط البوت"),
        ["جيميني"] = ("gemini_reply", "فهم الرد", "وعد أو دفع أو ظرف"),
        ["gemini"] = ("gemini_reply", "فهم الرد", "وعد أو دفع أو ظرف"),
        ["موافقة"] = ("owner_approval", "موافقتك", "لا فلوس تُسجَّل دون ضغطتك"),
        ["استنى"] = ("wait_followup", "متابعة", "انتظار ومتابعة دون إزعاج"),
        ["متابعة"] = ("wait_followup", "متابعة", "انتظار ومتابعة دون إزعاج"),
        ["ايميل"] = ("gmail_notify", "إيميل", "تنبيه بالإيميل"),
        ["إيميل"] = ("gmail_notify", "إيميل", "تنبيه بالإيميل"),
        ["gmail"] = ("gmail_notify", "إيميل", "تنبيه بالإيميل"),
        ["متأخر"] = ("trigger_overdue", "قسط متأخر", "الشركة تراقب الأقساط")
    };

    public static (string DefinitionJson, string Reply, string Explanation) ApplyLocal(
        string message, string currentDefinitionJson)
    {
        var root = ParseRoot(currentDefinitionJson);
        var nodes = root["nodes"]!.AsArray();
        var edges = root["edges"]?.AsArray() ?? new JsonArray();
        root["edges"] = edges;
        var text = message.Trim();

        if (ContainsAny(text, "اشرح", "شرح", "هيمشي ازاي", "هيمشي إزاي"))
            return (root.ToJsonString(), "ده شرح الفلو الحالي:", Explain(root));

        if (ContainsAny(text, "شيل", "احذف", "امسح"))
        {
            var target = Keywords.FirstOrDefault(k => text.Contains(k.Key, StringComparison.OrdinalIgnoreCase));
            if (target.Key != null)
            {
                var node = nodes.FirstOrDefault(n => n?["type"]?.GetValue<string>() == target.Value.Type);
                if (node != null && nodes.Count > 1)
                {
                    var id = node["id"]!.GetValue<string>();
                    nodes.Remove(node);
                    for (var i = edges.Count - 1; i >= 0; i--)
                    {
                        if (edges[i]?["from"]?.GetValue<string>() == id || edges[i]?["to"]?.GetValue<string>() == id)
                            edges.RemoveAt(i);
                    }
                    return (root.ToJsonString(), $"شلت خطوة «{target.Value.Title}» من الفلو.", Explain(root));
                }
            }
            return (root.ToJsonString(), "حدّد لي اسم الخطوة اللي أشيلها، زي: شيل تيليجرام.", Explain(root));
        }

        if (ContainsAny(text, "كمّل", "كمل", "اكمل", "أكمل"))
        {
            var present = nodes.Select(n => n?["type"]?.GetValue<string>()).ToHashSet();
            var order = new[] { "customer_card", "telegram", "gemini_reply", "owner_approval", "wait_followup" };
            var missing = order.FirstOrDefault(t => !present.Contains(t));
            if (missing == null)
                return (root.ToJsonString(), "الفلو مكتمل أصلًا: كارت وTelegram وفهم رد وموافقتك ومتابعة.", Explain(root));
            var added = AddNode(root, missing);
            return (root.ToJsonString(), $"كمّلت الفلو وضفت خطوة «{added}».", Explain(root));
        }

        var match = Keywords.FirstOrDefault(k => text.Contains(k.Key, StringComparison.OrdinalIgnoreCase));
        if (match.Key != null && ContainsAny(text, "ضيف", "أضف", "اضف", "زود", "حط", "add"))
        {
            if (nodes.Any(n => n?["type"]?.GetValue<string>() == match.Value.Type))
                return (root.ToJsonString(), $"خطوة «{match.Value.Title}» موجودة أصلًا في الفلو.", Explain(root));
            var added = AddNode(root, match.Value.Type);
            return (root.ToJsonString(), $"ضفت خطوة «{added}» وربطتها بآخر خطوة.", Explain(root));
        }

        return (root.ToJsonString(),
            "أقدر أضيف أو أشيل خطوة أو أكمّل الفلو أو أشرحه. جرّب: «ضيف كارت عميل» أو «كمّل على الفلو» أو «اشرح الفلو».",
            Explain(root));
    }

    public static string AddNode(JsonObject root, string type)
    {
        var nodes = root["nodes"]!.AsArray();
        var edges = root["edges"]?.AsArray() ?? new JsonArray();
        root["edges"] = edges;
        var info = Keywords.Values.FirstOrDefault(v => v.Type == type);
        var title = info.Title ?? type;
        var description = info.Description ?? string.Empty;
        var id = "n" + Guid.NewGuid().ToString("N")[..8];
        var x = 700 - (nodes.Count % 4) * 200;
        var y = 60 + (nodes.Count / 4) * 160;
        var lastId = nodes.LastOrDefault()?["id"]?.GetValue<string>();
        nodes.Add(CompanyFlowTemplates.Node(id, type, x, y, title, description));
        if (!string.IsNullOrEmpty(lastId)) edges.Add(CompanyFlowTemplates.Edge(lastId, id));
        return title;
    }

    public static string Explain(JsonObject root)
    {
        var titles = root["nodes"]!.AsArray()
            .Select(n => n?["title"]?.GetValue<string>() ?? n?["type"]?.GetValue<string>() ?? "خطوة")
            .ToList();
        return "الفلو هيمشي كده: " + string.Join(" ← ", titles) +
               ". الشركة تشتغل في الخلفية، ولا فلوس تُسجَّل إلا بموافقتك.";
    }

    public static JsonObject ParseRoot(string definitionJson)
    {
        try
        {
            if (JsonNode.Parse(definitionJson) is JsonObject obj && obj["nodes"] is JsonArray)
            {
                obj["edges"] ??= new JsonArray();
                return obj;
            }
        }
        catch (JsonException) { /* fallback للقالب */ }
        return JsonNode.Parse(CompanyFlowTemplates.BuildDefinitionJson("collect-overdue"))!.AsObject();
    }

    public static HashSet<string> NodeTypes(string definitionJson)
    {
        var root = ParseRoot(definitionJson);
        return root["nodes"]!.AsArray()
            .Select(n => n?["type"]?.GetValue<string>() ?? string.Empty)
            .Where(t => t.Length > 0).ToHashSet();
    }

    public static string RootString(string definitionJson, string key, string fallback)
    {
        var root = ParseRoot(definitionJson);
        return root[key]?.GetValue<string>() ?? fallback;
    }

    public static int RootInt(string definitionJson, string key, int fallback)
    {
        var root = ParseRoot(definitionJson);
        try { return root[key]?.GetValue<int>() ?? fallback; }
        catch { return fallback; }
    }

    private static bool ContainsAny(string text, params string[] needles)
        => needles.Any(n => text.Contains(n, StringComparison.OrdinalIgnoreCase));
}
