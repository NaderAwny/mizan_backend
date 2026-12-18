using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.WhatsApp;
using Mizan.Application.Interfaces;
using Mizan.Core.Text;

namespace Mizan.Infrastructure.Services.WhatsApp;

/// <summary>
/// إرسال قوالب Utility عبر WhatsApp Cloud API الرسمي من Meta.
/// مقفل افتراضياً من الإعدادات؛ أي نقص في الإعداد يرفض الإرسال من غير أي طلب شبكة.
/// التوكن لا يُسجَّل في اللوجز أبداً، وأخطاء المزود تُختصر في كود آمن.
/// </summary>
public class WhatsAppCloudApiSender : IWhatsAppSender
{
    private const string GraphApiBaseUrl = "https://graph.facebook.com/v21.0";

    private readonly HttpClient _httpClient;
    private readonly WhatsAppApiOptions _options;
    private readonly ILogger<WhatsAppCloudApiSender> _logger;

    public WhatsAppCloudApiSender(
        HttpClient httpClient,
        IOptions<WhatsAppApiOptions> options,
        ILogger<WhatsAppCloudApiSender> logger)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _logger = logger;

        if (_options.TimeoutSeconds > 0)
            _httpClient.Timeout = TimeSpan.FromSeconds(_options.TimeoutSeconds);
    }

    public bool IsConfigured => _options.IsConfigured;

    public async Task<WhatsAppSendResult> SendTemplateAsync(
        WhatsAppTemplateMessage message,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
        {
            _logger.LogDebug("WhatsApp template send skipped: disabled or not fully configured.");
            return new WhatsAppSendResult(false, null, "not_configured");
        }

        if (string.IsNullOrWhiteSpace(message.ToPhoneDigits))
            return new WhatsAppSendResult(false, null, "invalid_phone");

        var requestBody = new
        {
            messaging_product = "whatsapp",
            to = message.ToPhoneDigits,
            type = "template",
            template = new
            {
                name = _options.TemplateName,
                language = new { code = _options.TemplateLanguage },
                components = new object[]
                {
                    new
                    {
                        type = "body",
                        parameters = new object[]
                        {
                            new { type = "text", text = message.ContactName },
                            // المبلغ رقم منسق بفواصل آلاف بس، لأن نص القالب المعتمد
                            // بيضيف «جنيه» بعد المتغير (شوف docs/WHATSAPP_API_SETUP.md).
                            new { type = "text", text = NotificationText.Amount(message.Amount) },
                            new { type = "text", text = NotificationText.ArabicDate(message.DueDateLocal) }
                        }
                    }
                }
            }
        };

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"{GraphApiBaseUrl}/{_options.PhoneNumberId}/messages");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.AccessToken);
            request.Content = JsonContent.Create(requestBody);

            using var response = await _httpClient.SendAsync(request, cancellationToken);
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                var errorCode = ExtractProviderErrorCode(responseBody)
                    ?? $"http_{(int)response.StatusCode}";
                _logger.LogWarning(
                    "WhatsApp Cloud API send failed: status={StatusCode} errorCode={ErrorCode}",
                    (int)response.StatusCode, errorCode);
                return new WhatsAppSendResult(false, null, errorCode);
            }

            var providerMessageId = ExtractProviderMessageId(responseBody);
            return new WhatsAppSendResult(true, providerMessageId, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // من غير تفاصيل الطلب/التوكن في السجل.
            _logger.LogWarning("WhatsApp Cloud API send error: {ErrorType}", ex.GetType().Name);
            return new WhatsAppSendResult(false, null, "network_error");
        }
    }

    private static string? ExtractProviderMessageId(string responseBody)
    {
        try
        {
            using var document = JsonDocument.Parse(responseBody);
            if (document.RootElement.TryGetProperty("messages", out var messages)
                && messages.ValueKind == JsonValueKind.Array
                && messages.GetArrayLength() > 0
                && messages[0].TryGetProperty("id", out var id)
                && id.ValueKind == JsonValueKind.String)
            {
                return id.GetString();
            }
        }
        catch (JsonException)
        {
            // رد غير متوقع: الإرسال نجح HTTP لكن من غير معرف لربط الـ Webhook.
        }

        return null;
    }

    private static string? ExtractProviderErrorCode(string responseBody)
    {
        try
        {
            using var document = JsonDocument.Parse(responseBody);
            if (document.RootElement.TryGetProperty("error", out var error)
                && error.TryGetProperty("code", out var code))
            {
                return code.ValueKind == JsonValueKind.Number
                    ? $"provider_{code.GetInt64()}"
                    : null;
            }
        }
        catch (JsonException)
        {
            // جسم خطأ غير JSON: يكفي كود HTTP.
        }

        return null;
    }
}
