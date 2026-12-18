using Microsoft.Extensions.Logging;
using Mizan.Application.Interfaces;

namespace Mizan.Infrastructure.Services.WhatsApp;

/// <summary>مرسل واتساب معطّل: يُسجَّل عندما تكون الخدمة مقفلة أو الإعداد ناقصاً (نفس نمط NoOpPush).</summary>
public class NoOpWhatsAppSender : IWhatsAppSender
{
    private readonly ILogger<NoOpWhatsAppSender> _logger;

    public NoOpWhatsAppSender(ILogger<NoOpWhatsAppSender> logger)
    {
        _logger = logger;
    }

    public bool IsConfigured => false;

    public Task<WhatsAppSendResult> SendTemplateAsync(
        WhatsAppTemplateMessage message,
        CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("WhatsApp send skipped (disabled or not configured).");
        return Task.FromResult(new WhatsAppSendResult(false, null, "not_configured"));
    }
}
