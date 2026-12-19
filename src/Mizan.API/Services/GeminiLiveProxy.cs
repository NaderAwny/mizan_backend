using System.Net.WebSockets;
using System.Text;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Assistant;
using Mizan.Infrastructure.Services.Gemini;

namespace Mizan.API.Services;

/// <summary>
/// أساس بروكسي Gemini Live عبر WebSocket: الموبايل بيكلم السيرفر (JWT)،
/// والسيرفر بيكلم Gemini بالمفتاح اللي على السيرفر بس — المفتاح مش بيروح للموبايل أبداً.
/// مقفل افتراضياً (Speech:LiveProxyEnabled=false) ولازم Speech:LiveModel يتظبط قبل الفتح.
/// أول رسالة من الموبايل لازم تكون setup فيها نفس الموديل المسموح، غير كده الاتصال بيترفض.
/// </summary>
public class GeminiLiveProxy
{
    private const int BufferSize = 64 * 1024;
    private const int MaxSetupBytes = 64 * 1024;

    private readonly SpeechOptions _speechOptions;
    private readonly GeminiOptions _geminiOptions;
    private readonly ILogger<GeminiLiveProxy> _logger;

    public GeminiLiveProxy(
        IOptions<SpeechOptions> speechOptions,
        IOptions<GeminiOptions> geminiOptions,
        ILogger<GeminiLiveProxy> logger)
    {
        _speechOptions = speechOptions.Value;
        _geminiOptions = geminiOptions.Value;
        _logger = logger;
    }

    public bool IsEnabled =>
        _speechOptions.LiveProxyEnabled &&
        !string.IsNullOrWhiteSpace(_speechOptions.LiveModel) &&
        !string.IsNullOrWhiteSpace(_geminiOptions.ApiKey);

    public async Task HandleAsync(WebSocket clientSocket, CancellationToken cancellationToken)
    {
        // أول إطار: setup من الموبايل — نتحقق إنه للموديل المسموح بس
        var (setupBytes, setupType) = await ReceiveFullMessageAsync(
            clientSocket, MaxSetupBytes, cancellationToken);
        if (setupBytes == null || setupType != WebSocketMessageType.Text)
        {
            await CloseQuietlyAsync(clientSocket, "setup مطلوب أولاً");
            return;
        }

        var setupText = Encoding.UTF8.GetString(setupBytes);
        if (!setupText.Contains(_speechOptions.LiveModel, StringComparison.Ordinal))
        {
            _logger.LogWarning("Gemini Live proxy rejected setup for non-allowed model.");
            await CloseQuietlyAsync(clientSocket, "الموديل ده مش مسموح");
            return;
        }

        using var upstream = new ClientWebSocket();
        upstream.Options.SetRequestHeader("x-goog-api-key", _geminiOptions.ApiKey);
        var upstreamUri = new Uri(
            "wss://generativelanguage.googleapis.com/ws/" +
            "google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent");

        await upstream.ConnectAsync(upstreamUri, cancellationToken);
        await upstream.SendAsync(
            new ArraySegment<byte>(setupBytes), WebSocketMessageType.Text, true, cancellationToken);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var clientToUpstream = PumpAsync(clientSocket, upstream, linked.Token);
        var upstreamToClient = PumpAsync(upstream, clientSocket, linked.Token);

        var finished = await Task.WhenAny(clientToUpstream, upstreamToClient);
        linked.Cancel();
        try
        {
            await Task.WhenAll(clientToUpstream, upstreamToClient);
        }
        catch (OperationCanceledException)
        {
            // إغلاق طبيعي من أحد الطرفين
        }
        catch (WebSocketException)
        {
            // الطرف التاني قفل فجأة
        }

        _ = finished;
        await CloseQuietlyAsync(clientSocket, "انتهت الجلسة");
        await CloseQuietlyAsync(upstream, "انتهت الجلسة");
    }

    private static async Task PumpAsync(WebSocket from, WebSocket to, CancellationToken cancellationToken)
    {
        var buffer = new byte[BufferSize];
        while (from.State == WebSocketState.Open && to.State == WebSocketState.Open)
        {
            var result = await from.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
                break;

            await to.SendAsync(
                new ArraySegment<byte>(buffer, 0, result.Count),
                result.MessageType,
                result.EndOfMessage,
                cancellationToken);
        }
    }

    private static async Task<(byte[]? Bytes, WebSocketMessageType Type)> ReceiveFullMessageAsync(
        WebSocket socket,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        WebSocketMessageType type;

        do
        {
            var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);
            type = result.MessageType;
            if (type == WebSocketMessageType.Close)
                return (null, type);

            memory.Write(buffer, 0, result.Count);
            if (memory.Length > maxBytes)
                return (null, type);

            if (result.EndOfMessage)
                break;
        }
        while (true);

        return (memory.ToArray(), type);
    }

    private static async Task CloseQuietlyAsync(WebSocket socket, string reason)
    {
        try
        {
            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                await socket.CloseAsync(
                    WebSocketCloseStatus.NormalClosure, reason, CancellationToken.None);
            }
        }
        catch (WebSocketException)
        {
            // مقفول أصلاً
        }
    }
}
