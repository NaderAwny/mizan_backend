using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Mizan.Application.Interfaces;

namespace Mizan.Infrastructure.BackgroundServices;

public class AssistantSessionCleanupWorker : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);
    private static readonly TimeSpan RetentionPeriod = TimeSpan.FromHours(24);

    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<AssistantSessionCleanupWorker> _logger;

    public AssistantSessionCleanupWorker(
        IServiceProvider serviceProvider,
        ILogger<AssistantSessionCleanupWorker> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("AssistantSessionCleanupWorker is starting.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Interval, stoppingToken);

                using var scope = _serviceProvider.CreateScope();
                var sessionStore = scope.ServiceProvider.GetRequiredService<IAssistantSessionStore>();

                var cleaned = await sessionStore.CleanupExpiredAsync(RetentionPeriod, stoppingToken);
                if (cleaned > 0)
                {
                    _logger.LogInformation("Cleaned up {Count} expired assistant sessions older than {Hours} hours.", cleaned, RetentionPeriod.TotalHours);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred while cleaning up expired assistant sessions.");
            }
        }

        _logger.LogInformation("AssistantSessionCleanupWorker is stopping.");
    }
}
