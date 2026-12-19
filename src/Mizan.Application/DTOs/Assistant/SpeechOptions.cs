namespace Mizan.Application.DTOs.Assistant;

/// <summary>إعدادات الصوت من السيرفر (قسم Speech في appsettings / متغيرات البيئة).</summary>
public class SpeechOptions
{
    public const string SectionName = "Speech";

    /// <summary>أقصى عدد مرات نطق جديدة لكل مستخدم في اليوم (بتوقيت مصر). الكاش مش بيتحسب.</summary>
    public int DailyLimitPerUser { get; set; } = 100;

    public int MaxTextLength { get; set; } = 500;
    public int CacheMinutes { get; set; } = 60;

    /// <summary>
    /// بروكسي Gemini Live عبر WebSocket — مقفل افتراضياً.
    /// لو اتفتح لازم LiveModel يتظبط، والمفتاح بيفضل على السيرفر بس.
    /// </summary>
    public bool LiveProxyEnabled { get; set; } = false;
    public string LiveModel { get; set; } = string.Empty;
}

public class SpeakRequest
{
    public string Text { get; set; } = string.Empty;
}
