using System.Text;
using ListingSearch.Web.Data;
using ListingSearch.Web.Listings;
using ListingSearch.Web.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ListingSearch.Web.Common;

// Origin: adapted from the /internal/diag endpoint in BeautifulDayRealty src/BeautifulDay.Web/Common/SiteEndpoints.cs at commit 342e38c (copied once, architecture 1.2).
// Owned here; adds the tenancy lines and the per-source lines of D1.3.

/// <summary><c>GET /internal/diag</c>: what the host really does, as plain text. Token rule of architecture section 3. No secret and no configuration value beyond the labels below.</summary>
public static class Diagnostics
{
    private static string AreaText(string? filter) => AreaFilter.Parse(filter).Count is var n && n == 0 ? "everywhere" : $"{n} parishes";

    public static void MapDiagnostics(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/internal/diag", async (HttpContext context, IConfiguration config, IHostEnvironment env, TrustedProxies trusted, IndexingPolicy policy,
            TenantResolver resolver, IOptionsMonitor<TenancyOptions> tenancy, IOptionsMonitor<AdminOptions> admin, IDbContextFactory<SearchDbContext> factory,
            SourceCutover cutover, Leads.LeadDelivery leadDelivery) =>
        {
            if (!InternalEndpoints.HasValidToken(context)) return Results.NotFound();

            var request = context.Request;
            var host = request.Host.Host.ToLowerInvariant();
            var remote = context.Connection.RemoteIpAddress;
            string Header(string name) => request.Headers.TryGetValue(name, out var v) && v.Count > 0 ? v.ToString() : "absent";
            // The forwarded-headers middleware moves a header it consumed to X-Original-Proto.
            var forwardedProto = request.Headers.ContainsKey("X-Forwarded-Proto") ? Header("X-Forwarded-Proto") : Header("X-Original-Proto");

            string Folder(string key)
            {
                var folder = SitePaths.Resolve(config, key, env.ContentRootPath);
                return folder is null ? "(not set)" : $"{folder} ({(SitePaths.IsWritable(folder) ? "writable" : "not writable")})";
            }

            var kinds = new List<string>();
            var sources = new List<string>();
            var leadLines = new List<string>();
            var cutoverText = "unknown";
            int applied = -1, pending = -1;
            TenantContext? tenantContext = null;
            try
            {
                await using var db = await factory.CreateUnscopedAsync(context.RequestAborted);
                if (await db.TenantDomains.AsNoTracking().AnyAsync(d => d.Host == host, context.RequestAborted)) kinds.Add("tenant");
                applied = (await db.Database.GetAppliedMigrationsAsync(context.RequestAborted)).Count();
                pending = (await db.Database.GetPendingMigrationsAsync(context.RequestAborted)).Count();

                var origin = $"{request.Scheme}://{request.Host}";
                var resolved = await resolver.ResolveAsync(host, "/", request.Query["account"].FirstOrDefault(), origin, context.RequestAborted);
                tenantContext = resolved.Context;

                var rows = await db.ListingSources.AsNoTracking().OrderBy(s => s.Code)
                    .Select(s => new { s.Id, s.Code, s.LastSuccessfulSyncUtc, s.Enabled, Running = s.SyncLockUtc != null, s.LastError, s.CountyOrParishFilter, s.SyncedCountyOrParishFilter }).ToListAsync(context.RequestAborted);
                cutoverText = (await cutover.PeekAsync(context.RequestAborted)).Describe();
                foreach (var s in rows)
                {
                    var count = await db.Listings.AsNoTracking().CountAsync(l => l.SourceId == s.Id && !l.Removed, context.RequestAborted);
                    var last = s.LastSuccessfulSyncUtc is { } t ? t.ToString("yyyy-MM-dd HH:mm:ss'Z'") : "never";
                    sources.Add($"source {s.Code}: listings {count}, last success {last}, last error {(string.IsNullOrEmpty(s.LastError) ? "no" : "yes")}, enabled {(s.Enabled ? "yes" : "no")}, running {(s.Running ? "yes" : "no")}, area {AreaText(s.CountyOrParishFilter)}{(AreaFilter.Same(s.CountyOrParishFilter, s.SyncedCountyOrParishFilter) ? "" : " (change pending)")}");
                    if (!string.IsNullOrEmpty(s.LastError)) sources.Add($"source {s.Code} error: {s.LastError.ReplaceLineEndings(" ")}");
                    var lease = await db.Listings.AsNoTracking().Where(l => l.SourceId == s.Id && !l.Removed && l.TypeBucket == "rental")
                        .GroupBy(l => l.LeaseAmountFrequency).Select(g => new { Value = g.Key, Count = g.Count() }).ToListAsync(context.RequestAborted);
                    if (lease.Count > 0)
                        sources.Add($"source {s.Code} lease frequency: " + string.Join(", ", lease
                            .Select(g => new { Text = string.IsNullOrWhiteSpace(g.Value) ? "(blank)" : g.Value.Trim().ReplaceLineEndings(" "), g.Count })
                            .GroupBy(g => g.Text).Select(g => new { Text = g.Key, Count = g.Sum(x => x.Count) })
                            .OrderByDescending(g => g.Count).ThenBy(g => g.Text, StringComparer.Ordinal).Take(8).Select(g => $"{g.Text} {g.Count}")));
                }

                foreach (var t in await db.Tenants.AsNoTracking().OrderBy(t => t.Key).Select(t => new { t.Id, t.Key, t.ThemeKey }).ToListAsync(context.RequestAborted))
                {
                    leadLines.Add($"appearance {t.Key}: {TenantThemes.Find(t.Key, t.ThemeKey)?.Key ?? TenantThemes.Classic}");
                    var waiting = await db.Leads.AsNoTracking().CountAsync(l => l.TenantId == t.Id && l.DeliveredUtc == null && l.FailedUtc == null, context.RequestAborted);
                    var gaveUp = await db.Leads.AsNoTracking().CountAsync(l => l.TenantId == t.Id && l.FailedUtc != null, context.RequestAborted);
                    var delivered = await db.Leads.AsNoTracking().Where(l => l.TenantId == t.Id && l.DeliveredUtc != null).MaxAsync(l => l.DeliveredUtc, context.RequestAborted);
                    leadLines.Add($"leads {t.Key}: configured {(leadDelivery.IsConfigured(t.Key) ? "yes" : "no")}, waiting {waiting}, gave up {gaveUp}, last delivered {(delivered is { } d ? d.ToString("yyyy-MM-dd HH:mm:ss'Z'") : "never")}");
                }
            }
            catch (Exception)
            {
                // reported as -1 below
            }
            if (tenancy.CurrentValue.Platform.Contains(host)) kinds.Add("platform");
            if (admin.CurrentValue.HostList.Contains(host)) kinds.Add("admin");
            if (kinds.Count == 0) kinds.Add("unknown");

            var lines = new List<string>
            {
                $"environment: {env.EnvironmentName}",
                $"scheme: {request.Scheme}",
                $"host: {request.Host}",
                $"host kind: {string.Join(", ", kinds)}",
                $"tenant: {tenantContext?.Tenant?.Key ?? "none"}",
                $"canonical origin: {tenantContext?.CanonicalOrigin ?? "none"}",
                $"remote: {remote?.ToString() ?? "none"}",
                $"remote trusted: {(trusted.IsTrusted(remote) ? "yes" : "no")}",
                $"X-Forwarded-Proto: {forwardedProto}",
                $"X-Forwarded-For: {Header("X-Forwarded-For")}",
                $"CF-Connecting-IP: {Header("CF-Connecting-IP")}",
                $"client address: {ClientAddress.Resolve(context, trusted)?.ToString() ?? "none"}",
                $"launch approved: {(policy.LaunchApproved ? "true" : "false")}",
                $"indexable: {(policy.IsIndexable(tenantContext, host) ? "yes" : "no")}",
                $"key folder: {Folder(SitePaths.KeyPathKey)}",
                $"media folder: {Folder(SitePaths.MediaPathKey)}",
                $"migrations applied: {applied}",
                $"pending: {pending}"
            };
            lines.Insert(lines.Count, $"cutover: {cutoverText}");
            lines.AddRange(sources);
            lines.AddRange(leadLines);

            context.Response.Headers.CacheControl = "no-store";
            return Results.Text(string.Join('\n', lines) + "\n", "text/plain", Encoding.UTF8);
        });
}
