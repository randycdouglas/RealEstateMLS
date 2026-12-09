using System.Text;

namespace ListingSearch.Web.Common;

public static class SiteEndpoints
{
    private const string Immutable = "public, max-age=31536000, immutable";

    public const string NoIndexHeaderValue = "noindex, nofollow";

    /// <summary>The prefixes an indexable site asks crawlers to leave alone (LS 8.1).</summary>
    public static readonly string[] DisallowedPrefixes = ["/admin", "/account", "/internal", "/api/", "/my/"];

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
            Results.Text(RobotsBody(policy.IsIndexable(ctx)), "text/plain", Encoding.UTF8));
    }

    public static string RobotsBody(bool indexable) =>
        indexable
            ? "User-agent: *\n" + string.Concat(DisallowedPrefixes.Select(p => $"Disallow: {p}\n"))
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

    /// <summary>The three static security headers on every response (D1.2). No CSP yet (L16).</summary>
    public static IApplicationBuilder UseStaticResponseHeaders(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                headers["X-Content-Type-Options"] = "nosniff";
                headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
                headers["X-Frame-Options"] = "DENY";
                return Task.CompletedTask;
            });
            await next(context);
        });
}
