using Mizan.Application.DTOs.Assistant;
using Mizan.Core.Enums;

namespace Mizan.Application.Helpers;

/// <summary>
/// Parser محلي محافظ جداً قبل Gemini (Sprint 2):
/// صيغ ثابتة بالكامل لأسئلة قراءة فقط، من غير مبالغ أو أسماء عملاء أو أي كتابة.
/// أي صيغة خارج القائمة ترجع null وتروح لـ Gemini زي ما هي.
/// أوامر التسجيل/الدفع/الحذف مؤجلة عمداً: غلطة فهم مبلغ أو اسم أخطر من تكلفة الاستدعاء.
/// </summary>
public static class AssistantLocalCommandParser
{
    // المفاتيح بعد ArabicTextNormalizer.Normalize (ألف موحدة، ة→ه، ى→ي، حروف صغيرة).
    private static readonly Dictionary<string, AssistantIntent> ExactPhrases = new()
    {
        ["مبيعات النهارده كام"] = AssistantIntent.SalesToday,
        ["مبيعات اليوم كام"] = AssistantIntent.SalesToday,
        ["بعت بكام النهارده"] = AssistantIntent.SalesToday,
        ["بعت بكام اليوم"] = AssistantIntent.SalesToday,
        ["قولي مبيعات النهارده"] = AssistantIntent.SalesToday,

        ["اجمالي الديون كام"] = AssistantIntent.TotalDebts,
        ["الديون كلها كام"] = AssistantIntent.TotalDebts,
        ["ليا كام بره"] = AssistantIntent.TotalDebts,

        ["مين عنده قسط متاخر"] = AssistantIntent.ListOverdueInstallments,
        ["مين متاخر عليا"] = AssistantIntent.ListOverdueInstallments,
        ["الاقساط المتاخره"] = AssistantIntent.ListOverdueInstallments,
        ["مين الاقساط المتاخره"] = AssistantIntent.ListOverdueInstallments,

        ["اقساط النهارده"] = AssistantIntent.ListDueToday,
        ["اقساط اليوم"] = AssistantIntent.ListDueToday,
        ["مين عليه قسط النهارده"] = AssistantIntent.ListDueToday,
        ["مين عليه قسط اليوم"] = AssistantIntent.ListDueToday
    };

    public static ParsedCommand? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var normalized = ArabicTextNormalizer.Normalize(text)
            .Trim('.', '؟', '?', '!', '،', ',');

        if (!ExactPhrases.TryGetValue(normalized, out var intent))
            return null;

        return new ParsedCommand
        {
            Intent = intent,
            FollowUpType = FollowUpType.None,
            Confidence = 1.0
        };
    }
}
