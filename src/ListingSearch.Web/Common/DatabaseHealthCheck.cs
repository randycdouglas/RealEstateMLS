using ListingSearch.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ListingSearch.Web.Common;

// Origin: adapted from BeautifulDayRealty src/BeautifulDay.Web/Common/DatabaseHealthCheck.cs at commit 342e38c (a five second timeout added). Owned here.

/// <summary>Healthy only when the database answers. Hand-written; no health-check package.</summary>
public sealed class DatabaseHealthCheck(IDbContextFactory<SearchDbContext> factory) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await using var db = await factory.CreateDbContextAsync(timeout.Token);
            return await db.Database.CanConnectAsync(timeout.Token)
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("Database does not answer.");
        }
        catch (Exception)
        {
            return HealthCheckResult.Unhealthy("Database does not answer.");
        }
    }
}
