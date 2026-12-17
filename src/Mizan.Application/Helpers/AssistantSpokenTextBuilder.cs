using System.Text.RegularExpressions;
using Mizan.Application.DTOs.Assistant;

namespace Mizan.Application.Helpers;

/// <summary>
/// يبني نسخة قصيرة قابلة للنطق (TTS) من رد المساعد نفسه،
/// من غير أي استدعاء إضافي لـ Gemini. النص المعروض (Message) لا يتغيّر.
/// </summary>
public static class AssistantSpokenTextBuilder
{
    private const int MaxSpokenLength = 240;

    private static readonly Regex EmojiRegex = new(
        @"[\u2600-\u27BF\uFE0F]|\p{Cs}",
        RegexOptions.Compiled);

    private static readonly Regex BulletRegex = new(
        @"(^|\n)\s*[•\-\*]\s*",
        RegexOptions.Compiled);

    private static readonly Regex WhitespaceRegex = new(
        @"\s+",
        RegexOptions.Compiled);

    /// <summary>
    /// يملأ SpokenText لو كان فارغاً. يرجع نفس الرد لتسهيل الاستخدام في مسارات الرجوع.
    /// </summary>
    public static AssistantResponse EnsureSpokenText(AssistantResponse response)
    {
        if (string.IsNullOrWhiteSpace(response.SpokenText))
        {
            response.SpokenText = Build(response);
        }

        return response;
    }

    public static string? Build(AssistantResponse response)
    {
        if (string.IsNullOrWhiteSpace(response.Message))
            return null;

        var text = response.Message.Trim();

        // عبارات الشاشة تتحول لعبارات كلام طبيعية.
        text = text.Replace("اضغط تأكيد للتنفيذ", "أكّد عشان أنفّذ");
        text = text.Replace("اضغط تأكيد", "أكّد");
        text = text.Replace("هل تريد التأكيد؟", "أكّد؟");

        text = EmojiRegex.Replace(text, string.Empty);
        text = BulletRegex.Replace(text, ". ");
        text = text.Replace("«", string.Empty).Replace("»", string.Empty);
        text = WhitespaceRegex.Replace(text, " ").Trim();
        text = text.Trim('.', ' ');

        if (string.IsNullOrWhiteSpace(text))
            return null;

        // أسئلة الاختيار: نطق عدد الخيارات بدل قراءة القائمة كلها.
        if (response.Options is { Count: > 0 } &&
            (response.Type == "clarification" || response.Type == "question"))
        {
            text = $"{text}. اختار رقم من 1 لـ {response.Options.Count}";
        }

        if (text.Length > MaxSpokenLength)
        {
            var cut = text.LastIndexOfAny(new[] { '.', '؟', '!' }, MaxSpokenLength);
            text = cut >= 80
                ? text[..(cut + 1)].Trim()
                : text[..MaxSpokenLength].TrimEnd() + "…";
        }

        return string.IsNullOrWhiteSpace(text) ? null : text;
    }
}
