using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Mizan.Application.Interfaces;
using Mizan.Core.Time;

namespace Mizan.Infrastructure.BackgroundServices;

/// <summary>
/// يفحص كل دقيقة، ولو الساعة 8 صباحاً بتوقيت مصر يبعت ملخص الصبح.
/// منع التكرار في نفس اليوم مسؤولية MorningBriefingService (علامة إشعار اليوم).
/// </summary>
public class MorningBriefingWorker : BackgroundService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(1);
    private const int BriefingHourEgypt = 8;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<MorningBriefingWorker> _logger;

    public MorningBriefingWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<MorningBriefingWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("🚀 MorningBriefingWorker background service started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (EgyptTime.NowLocal().Hour == BriefingHourEgypt)
                {
                    using var scope = _scopeFactory.CreateScope();
                    var briefingService = scope.ServiceProvider.GetRequiredService<IMorningBriefingService>();
                    int sentCount = await briefingService.SendDailyBriefingsAsync(stoppingToken);

                    if (sentCount > 0)
                    {
                        _logger.LogInformation("✅ Morning briefing sent to {Count} owners.", sentCount);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "❌ An error occurred during morning briefing execution.");
            }

            try
            {
                await Task.Delay(CheckInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        _logger.LogInformation("🛑 MorningBriefingWorker background service stopped.");
    }
}
