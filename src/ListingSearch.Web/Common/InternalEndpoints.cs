using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ListingSearch.Web.Data;
using ListingSearch.Web.Listings;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Web.Common;

/// <summary>
/// Token-protected <c>/internal/*</c> endpoints (architecture section 3): header <c>X-Internal-Token</c> equal to <c>Internal:JobToken</c>, otherwise the ordinary 404.
/// The listing-area endpoints (L10-A) also accept the dedicated <c>Internal:SettingsToken</c>, so the owner's admin can hold a key that cannot run jobs.
/// </summary>
public static class InternalEndpoints
{
    public const int MinimumTokenLength = 32;
    public const int MaxAreaBodyBytes = 8 * 1024;
    public const string JobTokenKey = "Internal:JobToken", SettingsTokenKey = "Internal:SettingsToken";

    /// <summary>True only when a token of at least 32 characters is configured and the header equals it (fixed-time comparison). Checks <c>Internal:JobToken</c> when no key is named.</summary>
    public static bool HasValidToken(HttpContext ctx, params string[] keys)
    {
        var config = ctx.RequestServices.GetRequiredService<IConfiguration>();
        var supplied = Encoding.UTF8.GetBytes(ctx.Request.Headers["X-Internal-Token"].ToString());
        var valid = false;
        foreach (var key in keys.Length == 0 ? [JobTokenKey] : keys)
        {
            var configured = config[key];
            if (string.IsNullOrEmpty(configured) || configured.Length < MinimumTokenLength) continue;
            if (supplied.Length > 0 && CryptographicOperations.FixedTimeEquals(supplied, Encoding.UTF8.GetBytes(configured))) valid = true;
        }
        return valid;
    }

    public static void MapInternalEndpoints(this WebApplication app)
    {
        app.MapDiagnostics();

        app.MapPost("/internal/run/sync", async (HttpContext ctx, SourceCutover cutover, IHostApplicationLifetime lifetime) =>
        {
            if (!HasValidToken(ctx)) return Results.NotFound();
            var results = await cutover.RunCycleAsync(force: true, lifetime.ApplicationStopping);
            var lines = results.Select(r => $"{r.SourceCode}: {r.Outcome}, fetched {r.Fetched}, inserted {r.Inserted}, updated {r.Updated}, removed {r.Removed}");
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.Text(string.Join("\n", lines) + "\n");
        }).DisableAntiforgery();

        app.MapGet("/internal/sources/{code}/area", async (HttpContext ctx, string code, IDbContextFactory<SearchDbContext> factory) =>
        {
            if (!HasValidToken(ctx, SettingsTokenKey, JobTokenKey)) return Results.NotFound();
            ctx.Response.Headers.CacheControl = "no-store";
            return await AreaStatusAsync(factory, code, ctx.RequestAborted) is { } status ? Results.Json(status) : Results.NotFound();
        });

        app.MapPost("/internal/sources/{code}/area", async (HttpContext ctx, string code, IDbContextFactory<SearchDbContext> factory, ILoggerFactory logs) =>
        {
            if (!HasValidToken(ctx, SettingsTokenKey, JobTokenKey)) return Results.NotFound();
            ctx.Response.Headers.CacheControl = "no-store";

            await using (var probe = await factory.CreateUnscopedAsync(ctx.RequestAborted))
                if (!await probe.ListingSources.AnyAsync(s => s.Code == code && s.ProviderKind == ListingProviderKind.ResoWebApi, ctx.RequestAborted)) return Results.NotFound();

            if (!TryReadParishes(await ReadBodyAsync(ctx.Request, ctx.RequestAborted), out var names)) return Results.Json(new { error = "Send a list of parish names." }, statusCode: 400);
            if (!AreaFilter.TryNormalize(names, out var stored, out var error)) return Results.Json(new { error }, statusCode: 400);

            await using (var db = await factory.CreateUnscopedAsync(ctx.RequestAborted))
                await db.ListingSources.Where(s => s.Code == code).ExecuteUpdateAsync(s => s.SetProperty(x => x.CountyOrParishFilter, stored), ctx.RequestAborted);
            var count = AreaFilter.Parse(stored).Count;
            var log = logs.CreateLogger("ListingSearch.Web.Common.InternalEndpoints");
            if (count == 0) log.LogWarning("Source {Code}: listing area set to everywhere", code);
            else log.LogWarning("Source {Code}: listing area set to {Count} parish(es)", code, count);
            return Results.Json(await AreaStatusAsync(factory, code, ctx.RequestAborted));
        }).DisableAntiforgery();
    }

    /// <summary>The body, read up to 8 KB; null when it is longer.</summary>
    private static async Task<string?> ReadBodyAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength > MaxAreaBodyBytes) return null;
        var buffer = new byte[MaxAreaBodyBytes + 1];
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await request.Body.ReadAsync(buffer.AsMemory(read), ct);
            if (n == 0) break;
            read += n;
        }
        return read > MaxAreaBodyBytes ? null : Encoding.UTF8.GetString(buffer, 0, read);
    }

    private static bool TryReadParishes(string? body, out List<string?> names)
    {
        names = [];
        if (string.IsNullOrWhiteSpace(body)) return false;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("parishes", out var list) || list.ValueKind != JsonValueKind.Array) return false;
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) return false;
                names.Add(item.GetString());
            }
            return true;
        }
        catch (JsonException) { return false; }
    }

    private static async Task<object?> AreaStatusAsync(IDbContextFactory<SearchDbContext> factory, string code, CancellationToken ct)
    {
        await using var db = await factory.CreateUnscopedAsync(ct);
        var s = await db.ListingSources.AsNoTracking().Where(x => x.Code == code && x.ProviderKind == ListingProviderKind.ResoWebApi)
            .Select(x => new { x.Id, x.CountyOrParishFilter, x.SyncedCountyOrParishFilter, Running = x.SyncLockUtc != null, x.LastSuccessfulSyncUtc, x.LastError }).FirstOrDefaultAsync(ct);
        if (s is null) return null;
        var parishes = AreaFilter.Parse(AreaFilter.Canonical(s.CountyOrParishFilter));
        var live = await db.Listings.AsNoTracking().CountAsync(l => l.SourceId == s.Id && !l.Removed, ct);
        var counts = parishes.Count == 0 ? new Dictionary<string, int>() : (await db.Listings.AsNoTracking()
            .Where(l => l.SourceId == s.Id && !l.Removed && l.CountyOrParish != null && parishes.Contains(l.CountyOrParish))
            .GroupBy(l => l.CountyOrParish!).Select(g => new { Name = g.Key, Count = g.Count() }).ToListAsync(ct))
            .ToDictionary(g => g.Name, g => g.Count, StringComparer.OrdinalIgnoreCase);
        return new
        {
            source = code,
            everywhere = parishes.Count == 0,
            parishes,
            pending = !AreaFilter.Same(s.CountyOrParishFilter, s.SyncedCountyOrParishFilter),
            running = s.Running,
            lastSuccessUtc = s.LastSuccessfulSyncUtc is { } t ? DateTime.SpecifyKind(t, DateTimeKind.Utc) : (DateTime?)null,
            lastPassFailed = !string.IsNullOrWhiteSpace(s.LastError),
            listings = live,
            byParish = parishes.Select(p => new { name = p, listings = counts.GetValueOrDefault(p) }).ToList()
        };
    }
}
