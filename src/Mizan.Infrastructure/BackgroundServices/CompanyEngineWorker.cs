using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Company;
using Mizan.Application.Interfaces;

namespace Mizan.Infrastructure.BackgroundServices;

/// <summary>
/// عامل محرك الشركة: يفحص الفلوز النشطة دوريًا. البديل عند نوم الاستضافة:
/// POST /api/company/run-cron بترويسة X-Cron-Key.
/// </summary>
public class CompanyEngineWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly CompanyOptions _options;
    private readonly ILogger<CompanyEngineWorker> _logger;

    public CompanyEngineWorker(
        IServiceScopeFactory scopeFactory,
        IOptions<CompanyOptions> options,
        ILogger<CompanyEngineWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.EngineEnabled)
        {
            _logger.LogInformation("Company engine worker disabled by configuration");
            return;
        }

        // مهلة بداية حتى يستقر التطبيق
        try { await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var engine = scope.ServiceProvider.GetRequiredService<ICompanyEngine>();
                var result = await engine.RunAsync(stoppingToken);
                _logger.LogInformation(
                    "Company engine run: owners={Owners} sent={Sent} skipped={Skipped} alerts={Alerts}",
                    result.OwnersProcessed, result.MessagesSent, result.MessagesSkipped, result.AlertsCreated);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Company engine worker iteration failed");
            }

            var interval = Math.Clamp(_options.EngineIntervalMinutes, 5, 720);
            try { await Task.Delay(TimeSpan.FromMinutes(interval), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
