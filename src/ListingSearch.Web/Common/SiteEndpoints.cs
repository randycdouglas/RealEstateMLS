using System.Text;

namespace ListingSearch.Web.Common;

public static class SiteEndpoints
{
    private const string Immutable = "public, max-age=31536000, immutable";

    public const string NoIndexHeaderValue = "noindex, nofollow";

    /// <summary>The prefixes an indexable site asks crawlers to leave alone (LS 8.1).</summary>
    public static readonly string[] DisallowedPrefixes = ["/admin", "/account", "/internal", "/api/", "/my/", "/inquiry/"];

    public static void MapSiteEndpoints(this WebApplication app)
    {
        // Tenant-resolved by the middleware (the path is not a static file); a request with no tenant never reaches this handler.
        app.MapGet("/theme.css", (HttpContext ctx, ILoggerFactory logs) =>
        {
            if (ctx.Items[Tenancy.TenantContext.ItemKey] is not Tenancy.TenantContext { Tenant: { } tenant }) return Results.NotFound();
            var theme = ThemeCss.Build(tenant.Brand, tenant.FontPair, logs.CreateLogger("ListingSearch.Theme"), tenant.Key);
            ctx.Response.Headers.CacheControl = ctx.Request.Query["v"] == theme.Version ? Immutable : "no-cache";
            return Results.Text(theme.Css, "text/css; charset=utf-8");
        });

        app.MapGet("/media/{name}", async (string name, MediaStore store, HttpContext ctx) =>
        {
            var found = await store.OpenAsync(name, ctx.RequestAborted);
            if (found is null) return Results.NotFound();
            ctx.Response.Headers.CacheControl = Immutable;
            return Results.Stream(found.Value.Stream, found.Value.Media.ContentType);
        });

        // Answers on every host, the admin-only host included (LS 8.1).
        app.MapGet("/robots.txt", (HttpContext ctx, IndexingPolicy policy) =>
            Results.Text(RobotsBody(policy.IsIndexable(ctx), (ctx.Items[Tenancy.TenantContext.ItemKey] as Tenancy.TenantContext)?.CanonicalOrigin), "text/plain", Encoding.UTF8));

        // The sitemap exists only while the site may be indexed (L16 4.4): the same rule as robots.txt.
        app.MapGet("/sitemap.xml", async (HttpContext ctx, IndexingPolicy policy, SiteMap map) =>
        {
            if (!policy.IsIndexable(ctx) || ctx.Items[Tenancy.TenantContext.ItemKey] is not Tenancy.TenantContext { Tenant: { } tenant }) return Results.NotFound();
            ctx.Response.Headers.CacheControl = "public, max-age=3600";
            return Results.Text(await map.GetAsync(tenant, ctx.RequestAborted), "application/xml", Encoding.UTF8);
        });
    }

    public static string RobotsBody(bool indexable, string? canonicalOrigin = null) =>
        indexable
            ? "User-agent: *\n" + string.Concat(DisallowedPrefixes.Select(p => $"Disallow: {p}\n")) + (string.IsNullOrEmpty(canonicalOrigin) ? "" : $"Sitemap: {canonicalOrigin}/sitemap.xml\n")
            : "User-agent: *\nDisallow: /\n";

    /// <summary><c>X-Robots-Tag: noindex, nofollow</c> on every response that is not indexable. Registered early so redirects carry it; decided when the
    /// response starts, by which time the tenant is known or known to be absent (D1.2).</summary>
    public static IApplicationBuilder UseIndexingHeader(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                var policy = context.RequestServices.GetRequiredService<IndexingPolicy>();
                if (!policy.IsIndexable(context)) context.Response.Headers["X-Robots-Tag"] = NoIndexHeaderValue;
                return Task.CompletedTask;
            });
            await next(context);
        });

}
