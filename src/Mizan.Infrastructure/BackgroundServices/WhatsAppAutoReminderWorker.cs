using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.WhatsApp;
using Mizan.Application.Interfaces;

namespace Mizan.Infrastructure.BackgroundServices;

/// <summary>
/// يفحص دورياً ويرسل تذكيرات WhatsApp API التلقائية لو مفعّلة ومُعدّة بالكامل.
/// لو مقفلة (الافتراضي) الخدمة نفسها ترجع صفر فوراً من غير توليد أو إرسال،
/// والسلوك اليدوي المجاني يفضل هو الأساس.
/// </summary>
public class WhatsAppAutoReminderWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly WhatsAppApiOptions _options;
    private readonly ILogger<WhatsAppAutoReminderWorker> _logger;

    public WhatsAppAutoReminderWorker(
        IServiceScopeFactory scopeFactory,
        IOptions<WhatsAppApiOptions> options,
        ILogger<WhatsAppAutoReminderWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("🚀 WhatsAppAutoReminderWorker background service started.");

        var checkInterval = TimeSpan.FromMinutes(
            _options.CheckIntervalMinutes > 0 ? _options.CheckIntervalMinutes : 60);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (_options.IsConfigured)
                {
                    using var scope = _scopeFactory.CreateScope();
                    var autoReminderService = scope.ServiceProvider
                        .GetRequiredService<IWhatsAppAutoReminderService>();
                    int sentCount = await autoReminderService.SendDueRemindersAsync(stoppingToken);

                    if (sentCount > 0)
                    {
                        _logger.LogInformation(
                            "✅ WhatsApp auto reminders sent: {Count}.", sentCount);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "❌ An error occurred during WhatsApp auto reminders execution.");
            }

            try
            {
                await Task.Delay(checkInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        _logger.LogInformation("🛑 WhatsAppAutoReminderWorker background service stopped.");
    }
}
