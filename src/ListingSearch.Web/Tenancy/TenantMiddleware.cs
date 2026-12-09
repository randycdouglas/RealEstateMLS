using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.StaticAssets;

namespace ListingSearch.Web.Tenancy;

/// <summary>Steps 1, 2 and 9 of LS 2.2, plus the two kinds of 404 and the 503.</summary>
public sealed class TenantMiddleware(RequestDelegate next, TenantResolver resolver, IWebHostEnvironment env)
{
    private static bool IsAdminPath(PathString p) => p.StartsWithSegments("/admin") || p.StartsWithSegments("/account");

    public async Task InvokeAsync(HttpContext ctx)
    {
        var path = ctx.Request.Path;

        // The branded not-found page is the re-execution of an unmatched request whose tenant is already known.
        if (ctx.Features.Get<IStatusCodeReExecuteFeature>() is not null)
        {
            if (ctx.Items[TenantContext.ItemKey] is TenantContext { Tenant: not null }) await next(ctx);
            else await PlainNotFound(ctx);
            return;
        }

        // /robots.txt answers on every host, the admin-only host included; the tenant (if the host has one) decides what it says.
        if (path == "/robots.txt")
        {
            var robotsHost = ctx.Request.Host.Host.ToLowerInvariant();
            var robotsOrigin = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
            var robots = await resolver.ResolveAsync(robotsHost, "/robots.txt", ctx.Request.Query["account"].FirstOrDefault(), robotsOrigin, ctx.RequestAborted);
            ctx.Items[TenantContext.ItemKey] = robots.Outcome == ResolveOutcome.Tenant ? robots.Context! : TenantContext.None;
            await next(ctx);
            return;
        }

        // 1. Framework paths, real static files, health, internal and media answer on any host with no tenant.
        if (IsSkipped(ctx))
        {
            await next(ctx);
            return;
        }

        var host = ctx.Request.Host.Host.ToLowerInvariant();

        // 2. /admin and /account only on admin hosts.
        if (IsAdminPath(path))
        {
            if (!resolver.IsAdminHost(host)) { await PlainNotFound(ctx); return; }
            ctx.Items[TenantContext.ItemKey] = TenantContext.None;
            await next(ctx);
            return;
        }

        var origin = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
        var result = await resolver.ResolveAsync(host, path.Value ?? "/", ctx.Request.Query["account"].FirstOrDefault(), origin, ctx.RequestAborted);
        switch (result.Outcome)
        {
            case ResolveOutcome.Tenant:
            case ResolveOutcome.PlatformPage:
                ctx.Items[TenantContext.ItemKey] = result.Context!;
                await next(ctx);
                return;
            case ResolveOutcome.Unavailable:
                await Unavailable(ctx);
                return;
            default:
                await PlainNotFound(ctx);
                return;
        }
    }

    private bool IsSkipped(HttpContext ctx)
    {
        var path = ctx.Request.Path;
        var value = path.Value ?? "/";
        if (value.StartsWith("/_", StringComparison.Ordinal)) return true;
        if (path.StartsWithSegments("/healthz") || path.StartsWithSegments("/internal") || path.StartsWithSegments("/media")) return true;
        // A fingerprinted asset URL (css/search.abc123.css) has no file of that name; the static-asset endpoint that matched it says so.
        if (ctx.GetEndpoint()?.Metadata.GetMetadata<StaticAssetDescriptor>() is not null) return true;
        return value.Length > 1 && env.WebRootFileProvider.GetFileInfo(value).Exists;
    }

    /// <summary>Where no tenant is known: text/plain, body exactly "Not found", no layout.</summary>
    public static async Task PlainNotFound(HttpContext ctx)
    {
        ctx.Response.StatusCode = StatusCodes.Status404NotFound;
        ctx.Response.ContentType = "text/plain; charset=utf-8";
        await ctx.Response.WriteAsync("Not found");
    }

    /// <summary>Suspended: 503 with Retry-After, no tenant name.</summary>
    private static async Task Unavailable(HttpContext ctx)
    {
        ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        ctx.Response.Headers.RetryAfter = "3600";
        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        ctx.Response.ContentType = "text/plain; charset=utf-8";
        await ctx.Response.WriteAsync("Temporarily unavailable");
    }
}
