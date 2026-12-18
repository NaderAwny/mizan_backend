using System.Security.Cryptography;
using System.Text;

namespace Mizan.Application.Helpers;

/// <summary>
/// التحقق من توقيع Webhook واتساب (X-Hub-Signature-256) بمقارنة ثابتة الزمن.
/// لو AppSecret غير مضبوط يرجع true حسب قرار المنتج (التحقق عند ضبطه)،
/// لكن يُنصح بشدة بضبطه قبل أي تفعيل فعلي.
/// </summary>
public static class WhatsAppWebhookSignature
{
    public static bool IsValid(string rawBody, string? signatureHeader, string? appSecret)
    {
        if (string.IsNullOrWhiteSpace(appSecret))
            return true;

        if (string.IsNullOrWhiteSpace(signatureHeader))
            return false;

        var provided = signatureHeader.Trim();
        if (provided.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase))
            provided = provided.Substring("sha256=".Length);

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(appSecret));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(rawBody ?? string.Empty));
        var expected = Convert.ToHexString(hash).ToLowerInvariant();

        var providedBytes = Encoding.UTF8.GetBytes(provided.ToLowerInvariant());
        var expectedBytes = Encoding.UTF8.GetBytes(expected);

        return providedBytes.Length == expectedBytes.Length
            && CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes);
    }

    /// <summary>مقارنة ثابتة الزمن لتوكن تحقق الـ Webhook (hub.verify_token).</summary>
    public static bool VerifyTokenMatches(string? providedToken, string? expectedToken)
    {
        if (string.IsNullOrWhiteSpace(expectedToken) || string.IsNullOrWhiteSpace(providedToken))
            return false;

        var providedBytes = Encoding.UTF8.GetBytes(providedToken);
        var expectedBytes = Encoding.UTF8.GetBytes(expectedToken);

        return providedBytes.Length == expectedBytes.Length
            && CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes);
    }
}
