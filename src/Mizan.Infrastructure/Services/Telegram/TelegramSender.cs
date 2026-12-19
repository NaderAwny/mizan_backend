using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Telegram;
using Mizan.Application.Interfaces;

namespace Mizan.Infrastructure.Services.Telegram;

/// <summary>
/// إرسال فعلي لتيليجرام Bot API. التوكن بييجي من البيئة بس وبيفضل على السيرفر.
/// لو تيليجرام مقفل أو مفيش توكن: no-op بيرجع false — مفيش أي طلب خارجي.
/// </summary>
public class TelegramSender : ITelegramSender
{
    private readonly HttpClient _httpClient;
    private readonly TelegramOptions _options;
    private readonly ILogger<TelegramSender> _logger;

    public TelegramSender(
        HttpClient httpClient,
        IOptions<TelegramOptions> options,
        ILogger<TelegramSender> logger)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _logger = logger;
    }

    private bool CanSend => _options.Enabled && !string.IsNullOrWhiteSpace(_options.BotToken);

    public Task<bool> SendMessageAsync(long chatId, string text, CancellationToken cancellationToken = default)
    {
        return PostAsync("sendMessage", new { chat_id = chatId, text }, cancellationToken);
    }

    public Task<bool> SendApprovalAsync(
        long chatId,
        Guid approvalId,
        string summary,
        CancellationToken cancellationToken = default)
    {
        var body = new
        {
            chat_id = chatId,
            text = $"طلب موافقة من فريق ميزان:\n{summary}",
            reply_markup = new
            {
                inline_keyboard = new[]
                {
                    new[]
                    {
                        new { text = "موافقة ✅", callback_data = $"approve:{approvalId}" },
                        new { text = "رفض ❌", callback_data = $"reject:{approvalId}" }
                    }
                }
            }
        };
        return PostAsync("sendMessage", body, cancellationToken);
    }

    public Task<bool> AnswerCallbackAsync(
        string callbackQueryId,
        string text,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(callbackQueryId))
            return Task.FromResult(false);

        return PostAsync(
            "answerCallbackQuery",
            new { callback_query_id = callbackQueryId, text },
            cancellationToken);
    }

    private async Task<bool> PostAsync(string method, object body, CancellationToken cancellationToken)
    {
        if (!CanSend)
            return false;

        try
        {
            // التوكن في الـ URL حسب Bot API — مش بيتلوج أبداً
            var url = $"https://api.telegram.org/bot{_options.BotToken}/{method}";
            using var response = await _httpClient.PostAsJsonAsync(url, body, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "Telegram {Method} failed with status {StatusCode}",
                    method, (int)response.StatusCode);
                return false;
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Telegram {Method} failed", method);
            return false;
        }
    }
}
