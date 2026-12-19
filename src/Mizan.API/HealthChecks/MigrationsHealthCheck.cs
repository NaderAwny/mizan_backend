using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Mizan.Infrastructure.Persistence;

namespace Mizan.API.HealthChecks;

/// <summary>
/// فحص صحة حقيقي: لو فيه migrations معلقة (لسه ما اتطبقتش على قاعدة البيانات)
/// الـ /health بيرجع Unhealthy بدل ما يقول إن كل حاجة تمام وهي مش تمام.
/// </summary>
public class MigrationsHealthCheck : IHealthCheck
{
    private readonly MizanDbContext _dbContext;

    public MigrationsHealthCheck(MizanDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (!_dbContext.Database.IsRelational())
                return HealthCheckResult.Healthy("قاعدة بيانات غير علائقية (Testing) — مفيش migrations.");

            var pending = (await _dbContext.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
            if (pending.Count > 0)
            {
                return HealthCheckResult.Unhealthy(
                    $"فيه {pending.Count} migration معلقة لسه ما اتطبقتش: {string.Join(", ", pending)}");
            }

            return HealthCheckResult.Healthy("كل الـ migrations مطبقة.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("مش قادر أتحقق من حالة الـ migrations.", ex);
        }
    }
}
