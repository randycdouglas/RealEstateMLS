namespace ListingSearch.Web.Common;

public static class SiteEndpoints
{
    private const string Immutable = "public, max-age=31536000, immutable";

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
    }
}
