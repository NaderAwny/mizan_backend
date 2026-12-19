using Mizan.Application.DTOs.Assistant;
using Mizan.Application.DTOs.Ledger;
using Mizan.Core.Entities;

namespace Mizan.Application.Interfaces;

public interface IGeminiClient
{
    /// <summary>المسار القديم (تصنيف أمر واحد). يفضل موجود للتوافق مع الاختبارات.</summary>
    Task<ParsedCommand> ParseCommandAsync(
        string text,
        AssistantContext context,
        IReadOnlyList<ChatMessageDto> history,
        SessionState? state,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// المسار الجديد (Function Calling). التنفيذ الافتراضي بيرجّع للمسار القديم،
    /// فأي كلاس اختبار (FakeGeminiClient) بيفضل يشتغل من غير تعديل.
    /// </summary>
    async Task<AssistantPlan> PlanAsync(
        string text,
        AssistantContext context,
        IReadOnlyList<ChatMessageDto> history,
        SessionState? state,
        CancellationToken cancellationToken = default)
    {
        var parsed = await ParseCommandAsync(text, context, history, state, cancellationToken);
        return new AssistantPlan { Action = parsed };
    }

    /// <summary>
    /// قراءة صورة دفتر ديون (Gemini Vision) وإرجاع سطور خام للمراجعة.
    /// التنفيذ الافتراضي بيرمي عشان الـ Fakes القديمة تفضل شغالة من غير تعديل.
    /// </summary>
    Task<LedgerScanResponse> ScanLedgerAsync(
        byte[] imageBytes,
        string mimeType,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException("مسح الدفتر غير مدعوم في هذا العميل.");

    /// <summary>
    /// نطق نص (Gemini TTS) وإرجاع WAV جاهز للتشغيل.
    /// التنفيذ الافتراضي بيرمي عشان الـ Fakes القديمة تفضل شغالة من غير تعديل.
    /// </summary>
    Task<byte[]> SpeakAsync(string text, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("النطق الصوتي غير مدعوم في هذا العميل.");
}
