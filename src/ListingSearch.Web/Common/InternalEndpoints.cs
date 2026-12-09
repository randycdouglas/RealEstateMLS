using System.Security.Cryptography;
using System.Text;
using ListingSearch.Web.Listings;

namespace ListingSearch.Web.Common;

/// <summary>Token-protected <c>/internal/*</c> endpoints (architecture section 3): header <c>X-Internal-Token</c> equal to <c>Internal:JobToken</c>, otherwise the ordinary 404.</summary>
public static class InternalEndpoints
{
    public const int MinimumTokenLength = 32;

    /// <summary>True only when a token of at least 32 characters is configured and the header equals it (fixed-time comparison).</summary>
    public static bool HasValidToken(HttpContext ctx)
    {
        var configured = ctx.RequestServices.GetRequiredService<IConfiguration>()["Internal:JobToken"];
        if (string.IsNullOrEmpty(configured) || configured.Length < MinimumTokenLength) return false;
        var supplied = ctx.Request.Headers["X-Internal-Token"].ToString();
        return supplied.Length > 0 && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied), Encoding.UTF8.GetBytes(configured));
    }

    public static void MapInternalEndpoints(this WebApplication app)
    {
        app.MapDiagnostics();

        app.MapPost("/internal/run/sync", async (HttpContext ctx, ListingSyncService sync) =>
        {
            if (!HasValidToken(ctx)) return Results.NotFound();
            var results = await sync.SyncAllAsync(force: true, ctx.RequestAborted);
            var lines = results.Select(r => $"{r.SourceCode}: {r.Outcome}, fetched {r.Fetched}, inserted {r.Inserted}, updated {r.Updated}, removed {r.Removed}");
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.Text(string.Join("\n", lines) + "\n");
        }).DisableAntiforgery();
    }
}
