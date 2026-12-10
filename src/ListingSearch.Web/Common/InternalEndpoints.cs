using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ListingSearch.Web.Data;
using ListingSearch.Web.Listings;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Web.Common;

/// <summary>
/// Token-protected <c>/internal/*</c> endpoints (architecture section 3): header <c>X-Internal-Token</c> equal to <c>Internal:JobToken</c>, otherwise the ordinary 404.
/// The listing-area endpoints (L10-A) and the tenant office endpoints (L10-R) also accept the dedicated <c>Internal:SettingsToken</c>, so the owner's admin can hold a key that cannot run jobs.
/// </summary>
public static partial class InternalEndpoints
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

        // Delivers due listing inquiries to the brokerage's own site (L8). Job token; the background worker does the same every 60 seconds.
        app.MapPost("/internal/run/leads", async (HttpContext ctx, Leads.LeadDrainer drainer) =>
        {
            if (!HasValidToken(ctx)) return Results.NotFound();
            ctx.Response.Headers.CacheControl = "no-store";
            var result = await drainer.DrainAsync(50, ctx.RequestAborted);
            return Results.Text($"sent: {result.Sent}, failed: {result.Failed}, remaining: {result.Remaining}\n");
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

        // The tenant's own office IDs (L10-R): which listings "ours=1" means. Same tokens as the listing-area endpoints.
        app.MapGet("/internal/tenants/{key}/offices", async (HttpContext ctx, string key, string? name, IDbContextFactory<SearchDbContext> factory) =>
        {
            if (!HasValidToken(ctx, SettingsTokenKey, JobTokenKey)) return Results.NotFound();
            ctx.Response.Headers.CacheControl = "no-store";
            return await OfficeStatusAsync(factory, key, name, ctx.RequestAborted) is { } status ? Results.Json(status) : Results.NotFound();
        });

        app.MapPost("/internal/tenants/{key}/offices", async (HttpContext ctx, string key, IDbContextFactory<SearchDbContext> factory, ILoggerFactory logs) =>
        {
            if (!HasValidToken(ctx, SettingsTokenKey, JobTokenKey)) return Results.NotFound();
            ctx.Response.Headers.CacheControl = "no-store";

            await using (var probe = await factory.CreateUnscopedAsync(ctx.RequestAborted))
                if (!await probe.Tenants.AnyAsync(t => t.Key == key, ctx.RequestAborted)) return Results.NotFound();

            if (!TryReadStrings(await ReadBodyAsync(ctx.Request, ctx.RequestAborted), "officeIds", out var ids)) return Results.Json(new { error = "Send a list of office IDs." }, statusCode: 400);
            if (!OfficeIds.TryNormalize(ids, out var stored, out var error)) return Results.Json(new { error }, statusCode: 400);

            await using (var db = await factory.CreateUnscopedAsync(ctx.RequestAborted))
                await db.Tenants.Where(t => t.Key == key).ExecuteUpdateAsync(s => s.SetProperty(x => x.OfficeMlsIds, stored), ctx.RequestAborted);
            logs.CreateLogger("ListingSearch.Web.Common.InternalEndpoints").LogWarning("Tenant {Key}: office IDs set ({Count})", key, OfficeIds.Parse(stored).Count);
            return Results.Json(await OfficeStatusAsync(factory, key, null, ctx.RequestAborted));
        }).DisableAntiforgery();

        // The look the brokerage chose on its own site (appearance sync, B2). Same tokens as the office endpoints. Body {"theme":"signature"}.
        app.MapGet("/internal/tenants/{key}/appearance", async (HttpContext ctx, string key, IDbContextFactory<SearchDbContext> factory) =>
        {
            if (!HasValidToken(ctx, SettingsTokenKey, JobTokenKey)) return Results.NotFound();
            ctx.Response.Headers.CacheControl = "no-store";
            return await AppearanceStatusAsync(factory, key, ctx.RequestAborted) is { } status ? Results.Json(status) : Results.NotFound();
        });

        app.MapPost("/internal/tenants/{key}/appearance", async (HttpContext ctx, string key, IDbContextFactory<SearchDbContext> factory, ILoggerFactory logs) =>
        {
            if (!HasValidToken(ctx, SettingsTokenKey, JobTokenKey)) return Results.NotFound();
            ctx.Response.Headers.CacheControl = "no-store";

            await using (var probe = await factory.CreateUnscopedAsync(ctx.RequestAborted))
                if (!await probe.Tenants.AnyAsync(t => t.Key == key, ctx.RequestAborted)) return Results.NotFound();

            var theme = TryReadTheme(await ReadBodyAsync(ctx.Request, ctx.RequestAborted));
            if (theme is null || !ThemeKeyPattern().IsMatch(theme) || !TenantThemes.Known(key).Contains(theme))
            {
                var shown = new string((theme ?? "").Where(c => !char.IsControl(c)).ToArray());
                if (shown.Length > 50) shown = shown[..50];
                return Results.Json(new { error = $"The search site does not have a look called '{shown}'." }, statusCode: 400);
            }

            await using (var db = await factory.CreateUnscopedAsync(ctx.RequestAborted))
                await db.Tenants.Where(t => t.Key == key).ExecuteUpdateAsync(s => s.SetProperty(x => x.ThemeKey, theme), ctx.RequestAborted);
            logs.CreateLogger("ListingSearch.Web.Common.InternalEndpoints").LogWarning("Tenant {Key}: appearance set to {Theme}", key, theme);
            return Results.Json(await AppearanceStatusAsync(factory, key, ctx.RequestAborted));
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

    private static bool TryReadParishes(string? body, out List<string?> names) => TryReadStrings(body, "parishes", out names);

    /// <summary>A JSON object whose <paramref name="property"/> is an array of strings; false for anything else.</summary>
    private static bool TryReadStrings(string? body, string property, out List<string?> names)
    {
        names = [];
        if (string.IsNullOrWhiteSpace(body)) return false;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty(property, out var list) || list.ValueKind != JsonValueKind.Array) return false;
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

    private sealed record OfficeRow(string Id, string? Name, int Listings, int Rentals);

    /// <summary>
    /// What the search site holds for a tenant's offices: one row per recorded ID (zeros included) and the offices whose name contains the tenant's name or a typed term.
    /// Counts cover listings that are not removed, in enabled sources the tenant subscribes to. Null when the tenant is unknown.
    /// </summary>
    private static async Task<object?> OfficeStatusAsync(IDbContextFactory<SearchDbContext> factory, string key, string? name, CancellationToken ct)
    {
        await using var db = await factory.CreateUnscopedAsync(ct);
        var tenant = await db.Tenants.AsNoTracking().Where(t => t.Key == key).Select(t => new { t.Id, t.Key, t.Name, t.OfficeMlsIds }).FirstOrDefaultAsync(ct);
        if (tenant is null) return null;

        var ids = OfficeIds.Parse(tenant.OfficeMlsIds);
        var sourceIds = db.TenantSources.AsNoTracking().Where(ts => ts.TenantId == tenant.Id && ts.Source.Enabled).Select(ts => ts.SourceId);
        var live = db.Listings.AsNoTracking().Where(l => !l.Removed && sourceIds.Contains(l.SourceId));

        var configured = new List<OfficeRow>();
        if (ids.Count > 0)
        {
            var rows = await live.Where(l => l.ListOfficeMlsId != null && ids.Contains(l.ListOfficeMlsId))
                .GroupBy(l => new { l.ListOfficeMlsId, l.ListOfficeName })
                .Select(g => new { Id = g.Key.ListOfficeMlsId!, Name = g.Key.ListOfficeName, Listings = g.Count(), Rentals = g.Count(l => l.TypeBucket == "rental") })
                .ToListAsync(ct);
            foreach (var id in ids)
            {
                var mine = rows.Where(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase)).ToList();
                var top = mine.Where(r => !string.IsNullOrWhiteSpace(r.Name)).OrderByDescending(r => r.Listings).ThenBy(r => r.Name, StringComparer.Ordinal).FirstOrDefault();
                configured.Add(new OfficeRow(id, top?.Name, mine.Sum(r => r.Listings), mine.Sum(r => r.Rentals)));
            }
        }

        var typed = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        var matchedOn = typed.Length is >= 3 and <= 80 ? typed : tenant.Name;
        var matches = (await live.Where(l => l.ListOfficeMlsId != null && l.ListOfficeName != null && l.ListOfficeName.Contains(matchedOn))
            .GroupBy(l => new { l.ListOfficeMlsId, l.ListOfficeName })
            .Select(g => new { Id = g.Key.ListOfficeMlsId!, Name = g.Key.ListOfficeName, Listings = g.Count(), Rentals = g.Count(l => l.TypeBucket == "rental") })
            .OrderByDescending(g => g.Listings).ThenBy(g => g.Id).ThenBy(g => g.Name)
            .Take(20).ToListAsync(ct))
            .Select(g => new OfficeRow(g.Id, g.Name, g.Listings, g.Rentals)).ToList();

        object Shape(OfficeRow r) => new { id = r.Id, name = r.Name, listings = r.Listings, rentals = r.Rentals };
        return new { tenant = tenant.Key, officeIds = ids, configured = configured.Select(Shape).ToList(), matchedOn, matches = matches.Select(Shape).ToList() };
    }

    [GeneratedRegex("^[a-z0-9-]{1,50}$")]
    private static partial Regex ThemeKeyPattern();

    /// <summary>The trimmed, lower-cased <c>theme</c> string of a JSON object body; null for anything else.</summary>
    private static string? TryReadTheme(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("theme", out var t) || t.ValueKind != JsonValueKind.String) return null;
            return t.GetString()?.Trim().ToLowerInvariant();
        }
        catch (JsonException) { return null; }
    }

    private static async Task<object?> AppearanceStatusAsync(IDbContextFactory<SearchDbContext> factory, string key, CancellationToken ct)
    {
        await using var db = await factory.CreateUnscopedAsync(ct);
        var tenant = await db.Tenants.AsNoTracking().Where(t => t.Key == key).Select(t => new { t.Key, t.ThemeKey }).FirstOrDefaultAsync(ct);
        if (tenant is null) return null;
        var theme = TenantThemes.Find(tenant.Key, tenant.ThemeKey)?.Key ?? TenantThemes.Classic;
        return new { tenant = tenant.Key, theme, known = TenantThemes.Known(tenant.Key) };
    }
}
