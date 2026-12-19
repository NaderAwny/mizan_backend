using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Assistant;
using Mizan.Application.Interfaces;
using Mizan.Core.Exceptions;
using Mizan.Core.Time;

namespace Mizan.Application.Services;

/// <summary>
/// نطق «يا ميزان» من السيرفر (Gemini TTS بنفس المفتاح، المفتاح مش بيروح للموبايل).
/// سقف يومي لكل مستخدم بتوقيت مصر + كاش للنصوص المتكررة (الكاش مش بيتحسب من السقف).
/// الكاش وعدّاد اليوم static عشان يفضلوا عايشين بين الطلبات من غير ما نمسك HttpClient.
/// </summary>
public class AssistantSpeechService : IAssistantSpeechService
{
    private readonly IGeminiClient _geminiClient;
    private readonly SpeechOptions _options;
    private readonly ILogger<AssistantSpeechService> _logger;

    private static readonly ConcurrentDictionary<string, (byte[] Wav, DateTime ExpiresAtUtc)> Cache = new();
    private static readonly ConcurrentDictionary<string, int> DailyCounts = new();
    private static readonly object CountLock = new();

    public AssistantSpeechService(
        IGeminiClient geminiClient,
        IOptions<SpeechOptions> options,
        ILogger<AssistantSpeechService> logger)
    {
        _geminiClient = geminiClient;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<byte[]> SpeakAsync(Guid userId, string text, CancellationToken cancellationToken = default)
    {
        var clean = (text ?? string.Empty).Trim();
        if (clean.Length == 0)
            throw new BadRequestException("النص المطلوب نطقه فاضي.");

        var maxLength = _options.MaxTextLength > 0 ? _options.MaxTextLength : 500;
        if (clean.Length > maxLength)
            throw new BadRequestException($"النص أطول من الحد المسموح ({maxLength} حرف). قصّره وحاول تاني.");

        var cacheKey = CacheKey(clean);
        if (Cache.TryGetValue(cacheKey, out var cached) && cached.ExpiresAtUtc > DateTime.UtcNow)
            return cached.Wav;

        ReserveDailyQuota(userId);

        byte[] wav;
        try
        {
            wav = await _geminiClient.SpeakAsync(clean, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Speech synthesis failed");
            throw new BadRequestException("خدمة الصوت مش متاحة دلوقتي. جرّب تاني بعد شوية.");
        }

        if (wav == null || wav.Length == 0)
            throw new BadRequestException("خدمة الصوت مش متاحة دلوقتي. جرّب تاني بعد شوية.");

        var cacheMinutes = _options.CacheMinutes > 0 ? _options.CacheMinutes : 60;
        Cache[cacheKey] = (wav, DateTime.UtcNow.AddMinutes(cacheMinutes));
        PruneCacheIfNeeded();
        return wav;
    }

    private void ReserveDailyQuota(Guid userId)
    {
        var limit = _options.DailyLimitPerUser;
        if (limit <= 0)
            return; // 0 أو أقل = من غير سقف (إعداد صريح من صاحب السيرفر)

        var egyptDate = EgyptTime.TodayLocal().ToString("yyyy-MM-dd");
        var key = $"{userId:N}:{egyptDate}";

        lock (CountLock)
        {
            var used = DailyCounts.GetValueOrDefault(key);
            if (used >= limit)
            {
                throw new TooManyRequestsException(
                    $"وصلت لحد النطق الصوتي النهارده ({limit} مرة). هيتجدد بكرة بتوقيت مصر.");
            }

            DailyCounts[key] = used + 1;

            // تنضيف عدّادات أيام قديمة عشان الذاكرة ما تكبرش
            if (DailyCounts.Count > 5000)
            {
                foreach (var oldKey in DailyCounts.Keys.Where(k => !k.EndsWith(egyptDate, StringComparison.Ordinal)).ToList())
                    DailyCounts.TryRemove(oldKey, out _);
            }
        }
    }

    private void PruneCacheIfNeeded()
    {
        if (Cache.Count <= 500)
            return;

        var now = DateTime.UtcNow;
        foreach (var entry in Cache.Where(e => e.Value.ExpiresAtUtc <= now).ToList())
            Cache.TryRemove(entry.Key, out _);
    }

    private static string CacheKey(string text)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash);
    }
}
