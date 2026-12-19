using Mizan.Application.DTOs.Assistant;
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
    /// <summary>
    /// توليد نص حر مقيد بتعليمات النظام (شات الفلو). الافتراضي null،
    /// فيرجع المستدعي للمنطق المحلي الآمن.
    /// </summary>
    Task<string?> GenerateTextAsync(
        string systemInstruction,
        string userText,
        CancellationToken cancellationToken = default)
        => Task.FromResult<string?>(null);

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
}
