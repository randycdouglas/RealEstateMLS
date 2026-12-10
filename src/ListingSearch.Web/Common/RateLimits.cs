using System.Threading.RateLimiting;

namespace ListingSearch.Web.Common;

// Origin: BeautifulDayRealty src/BeautifulDay.Web/Program.cs, AddRateLimiter (S6 5.4), adapted: partitioned by client address, fixed window, no queue.

/// <summary>The request rate limits (L8 inquiry posts; L16 search, listing and sitemap pages: GET only), partitioned per client address with <see cref="ClientAddress"/>. Everything else is unlimited.</summary>
public static class RateLimits
{
    public static void AddSiteRateLimiter(this IServiceCollection services) =>
        services.AddRateLimiter(o =>
        {
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(Partition);
            o.OnRejected = async (context, ct) =>
            {
                var response = context.HttpContext.Response;
                response.StatusCode = StatusCodes.Status429TooManyRequests;
                response.Headers.RetryAfter = "600";
                response.Headers.CacheControl = "no-store";
                response.ContentType = "text/plain; charset=utf-8";
                // A body is written so the status-code page does not replace this response.
                await response.WriteAsync("Too many requests. Please wait a few minutes and try again.", ct);
            };
        });

    /// <summary>True for a post of an inquiry form: <c>POST /listing/...</c>.</summary>
    public static bool IsInquiryPost(HttpRequest request) =>
        HttpMethods.IsPost(request.Method) && request.Path.StartsWithSegments("/listing");

    private static RateLimitPartition<string> Partition(HttpContext context)
    {
        var config = context.RequestServices.GetRequiredService<IConfiguration>();
        var address = ClientAddress.Resolve(context, context.RequestServices.GetRequiredService<TrustedProxies>())?.ToString() ?? "unknown";

        if (IsInquiryPost(context.Request))
        {
            return RateLimitPartition.GetFixedWindowLimiter("inq:" + address, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = Math.Max(1, config.GetValue("Leads:RateLimit:Permits", 5)),
                Window = TimeSpan.FromMinutes(Math.Max(1, config.GetValue("Leads:RateLimit:WindowMinutes", 10))),
                QueueLimit = 0,
                AutoReplenishment = true,
            });
        }
        if (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
        {
            var path = context.Request.Path;
            if (path.StartsWithSegments("/search")) return PerMinute("search:", address, config.GetValue("RateLimit:SearchPerMinute", 60));
            if (path.StartsWithSegments("/listing")) return PerMinute("listing:", address, config.GetValue("RateLimit:ListingPerMinute", 120));
            if (path.StartsWithSegments("/sitemap.xml")) return PerMinute("sitemap:", address, config.GetValue("RateLimit:SitemapPerMinute", 10));
        }
        return RateLimitPartition.GetNoLimiter("none");
    }

    private static RateLimitPartition<string> PerMinute(string kind, string address, int permits) =>
        RateLimitPartition.GetFixedWindowLimiter(kind + address, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = Math.Max(1, permits),
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true,
        });
}
