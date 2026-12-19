namespace Mizan.Infrastructure.Services.Gemini;

public class GeminiOptions
{
    public const string SectionName = "Gemini";

    public string ApiKey { get; set; } = string.Empty;
    public string Model { get; set; } = "gemini-3.5-flash-lite";
    public int TimeoutSeconds { get; set; } = 15;
    public int MaxRetries { get; set; } = 1;

    /// <summary>موديل النطق الصوتي (نفس مفتاح Gemini). قابل للتغيير من الإعدادات/البيئة.</summary>
    public string TtsModel { get; set; } = "gemini-3.8-flash-lite-tts";
    public string TtsVoice { get; set; } = "Kore";
}
