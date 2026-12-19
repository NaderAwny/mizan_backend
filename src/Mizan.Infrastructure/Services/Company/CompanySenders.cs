using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Company;
using Mizan.Application.Interfaces;

namespace Mizan.Infrastructure.Services.Company;

/// <summary>Telegram Bot API — فقط لو التوكن مهيأ؛ وإلا false بصدق ودون أي نداء شبكي.</summary>
public class TelegramSender : ITelegramSender
{
    private readonly HttpClient _httpClient;
    private readonly TelegramOptions _options;
    private readonly ILogger<TelegramSender> _logger;

    public TelegramSender(HttpClient httpClient, IOptions<TelegramOptions> options, ILogger<TelegramSender> logger)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _logger = logger;
    }

    public bool Configured => !string.IsNullOrWhiteSpace(_options.BotToken);

    public async Task<bool> SendAsync(long chatId, string text, CancellationToken ct = default)
    {
        if (!Configured) return false;
        try
        {
            var url = $"https://api.telegram.org/bot{_options.BotToken}/sendMessage";
            using var response = await _httpClient.PostAsJsonAsync(url, new { chat_id = chatId, text }, ct);
            if (!response.IsSuccessStatusCode)
                _logger.LogWarning("Telegram send failed with status {Status}", (int)response.StatusCode);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Telegram send exception");
            return false;
        }
    }
}

/// <summary>
/// Web Push قياسي بلا مكتبات خارجية: VAPID (RFC 8292, ES256) + تشفير حمولة aes128gcm (RFC 8291).
/// يعمل فقط لو مفاتيح VAPID مهيأة؛ وإلا Configured=false ولا إرسال.
/// iPhone: يحتاج إضافة كارت العميل للشاشة الرئيسية أولًا (iOS 16.4+).
/// </summary>
public class VapidWebPushSender : IWebPushSender
{
    private readonly HttpClient _httpClient;
    private readonly WebPushOptions _options;
    private readonly ILogger<VapidWebPushSender> _logger;

    public VapidWebPushSender(HttpClient httpClient, IOptions<WebPushOptions> options, ILogger<VapidWebPushSender> logger)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _logger = logger;
    }

    public bool Configured => _options.Configured;

    public async Task<bool> SendAsync(
        string endpoint, string p256dh, string auth, string title, string body,
        string? url = null, CancellationToken ct = default)
    {
        if (!Configured) return false;
        try
        {
            var payload = JsonSerializer.Serialize(new { title, body, url });
            var encrypted = EncryptPayload(Encoding.UTF8.GetBytes(payload), p256dh, auth);
            var jwt = CreateVapidJwt(endpoint);

            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new ByteArrayContent(encrypted)
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            request.Content.Headers.Add("Content-Encoding", "aes128gcm");
            request.Headers.Add("TTL", "86400");
            request.Headers.Authorization =
                new AuthenticationHeaderValue("vapid", $"t={jwt}, k={_options.PublicKey}");

            using var response = await _httpClient.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                _logger.LogWarning("WebPush send failed with status {Status}", (int)response.StatusCode);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "WebPush send exception");
            return false;
        }
    }

    internal string CreateVapidJwt(string endpoint)
    {
        var audience = new Uri(endpoint).GetLeftPart(UriPartial.Authority);
        var header = Base64Url(Encoding.UTF8.GetBytes("{\"typ\":\"JWT\",\"alg\":\"ES256\"}"));
        var exp = DateTimeOffset.UtcNow.AddHours(12).ToUnixTimeSeconds();
        var subject = string.IsNullOrWhiteSpace(_options.Subject) ? "mailto:admin@example.com" : _options.Subject;
        var claims = JsonSerializer.Serialize(new { aud = audience, exp, sub = subject });
        var payloadPart = Base64Url(Encoding.UTF8.GetBytes(claims));
        var signingInput = $"{header}.{payloadPart}";

        using var ecdsa = ImportVapidKey(_options.PublicKey, _options.PrivateKey);
        var signature = ecdsa.SignData(
            Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"{signingInput}.{Base64Url(signature)}";
    }

    internal static ECDsa ImportVapidKey(string publicKeyBase64Url, string privateKeyBase64Url)
    {
        var publicKey = FromBase64Url(publicKeyBase64Url); // 65 bytes: 0x04 || X || Y
        var privateKey = FromBase64Url(privateKeyBase64Url); // 32 bytes d
        if (publicKey.Length != 65 || publicKey[0] != 0x04)
            throw new InvalidOperationException("VAPID public key must be an uncompressed P-256 point");
        var parameters = new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = privateKey,
            Q = new ECPoint { X = publicKey[1..33], Y = publicKey[33..65] }
        };
        var ecdsa = ECDsa.Create();
        ecdsa.ImportParameters(parameters);
        return ecdsa;
    }

    /// <summary>RFC 8291 aes128gcm: salt(16) || rs(4) || idlen(1) || serverPublicKey(65) || ciphertext</summary>
    internal static byte[] EncryptPayload(byte[] plaintext, string p256dhBase64Url, string authBase64Url)
    {
        var clientPublic = FromBase64Url(p256dhBase64Url);
        var authSecret = FromBase64Url(authBase64Url);
        if (clientPublic.Length != 65 || clientPublic[0] != 0x04)
            throw new InvalidOperationException("Invalid subscription p256dh key");

        using var serverEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var serverParams = serverEcdh.ExportParameters(false);
        var serverPublic = new byte[65];
        serverPublic[0] = 0x04;
        serverParams.Q.X!.CopyTo(serverPublic, 1);
        serverParams.Q.Y!.CopyTo(serverPublic, 33);

        using var clientEcdh = ECDiffieHellman.Create();
        clientEcdh.ImportParameters(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = clientPublic[1..33], Y = clientPublic[33..65] }
        });
        var sharedSecret = serverEcdh.DeriveRawSecretAgreement(clientEcdh.PublicKey);

        // IKM = HKDF(salt=auth, ikm=shared, info="WebPush: info\0" || clientPublic || serverPublic)
        var keyInfo = Concat(Encoding.ASCII.GetBytes("WebPush: info\0"), clientPublic, serverPublic);
        var ikm = HKDF.DeriveKey(HashAlgorithmName.SHA256, sharedSecret, 32, authSecret, keyInfo);

        var salt = RandomNumberGenerator.GetBytes(16);
        var cek = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 16, salt,
            Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0"));
        var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 12, salt,
            Encoding.ASCII.GetBytes("Content-Encoding: nonce\0"));

        // حشوة: النص + 0x02 (آخر سجل)
        var padded = new byte[plaintext.Length + 1];
        plaintext.CopyTo(padded, 0);
        padded[^1] = 0x02;

        var ciphertext = new byte[padded.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(cek, 16))
        {
            aes.Encrypt(nonce, padded, ciphertext, tag);
        }

        const int recordSize = 4096;
        var header = new byte[16 + 4 + 1 + 65];
        salt.CopyTo(header, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(
            header.AsSpan(16, 4), (uint)recordSize);
        header[20] = 65;
        serverPublic.CopyTo(header, 21);

        return Concat(header, ciphertext, tag);
    }

    internal static byte[] FromBase64Url(string value)
    {
        var s = value.Trim().Replace('-', '+').Replace('_', '/');
        s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
        return Convert.FromBase64String(s);
    }

    internal static string Base64Url(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Concat(params byte[][] parts)
    {
        var result = new byte[parts.Sum(p => p.Length)];
        var offset = 0;
        foreach (var part in parts)
        {
            part.CopyTo(result, offset);
            offset += part.Length;
        }
        return result;
    }
}
