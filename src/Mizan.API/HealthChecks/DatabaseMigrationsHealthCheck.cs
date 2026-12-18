using Microsoft.EntityFrameworkCore;
using Mizan.Infrastructure.Persistence;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Mizan.API.HealthChecks;

/// <summary>
/// Reports Unhealthy while EF Core migrations are still pending, so /health
/// never claims the app is fine while it serves traffic against an outdated
/// schema (the failure mode behind the transactions/statistics 500s).
/// </summary>
public class DatabaseMigrationsHealthCheck : IHealthCheck
{
    private readonly MizanDbContext _dbContext;

    public DatabaseMigrationsHealthCheck(MizanDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var pending = (await _dbContext.Database
                .GetPendingMigrationsAsync(cancellationToken)).ToList();

            return pending.Count == 0
                ? HealthCheckResult.Healthy("Database schema is up to date.")
                : HealthCheckResult.Unhealthy(
                    $"{pending.Count} EF Core migration(s) pending: {string.Join(", ", pending)}");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("Could not check database migrations.", ex);
        }
    }
}
