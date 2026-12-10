using System.Text.RegularExpressions;

namespace ListingSearch.Web.Common;

/// <summary>
/// The Content-Security-Policy value (L16 4.1). Pure: built from configuration only. The site has no inline script or style and one same-origin module, so the policy is strict;
/// images may also come from the feed's photo hosts (<c>Sources:*:MediaHosts</c>).
/// </summary>
public static partial class ContentSecurityPolicy
{
    [GeneratedRegex(@"^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)*$")]
    private static partial Regex HostPattern();

    public static bool IsBareHost(string? value) => value is not null && value.Length <= 253 && HostPattern().IsMatch(value);

    /// <summary>Every <c>Sources:*:MediaHosts</c> entry as <c>(source code, entry)</c>, blanks dropped, not yet validated.</summary>
    public static IEnumerable<(string Source, string Host)> MediaHostEntries(IConfiguration config) =>
        config.GetSection("Sources").GetChildren().SelectMany(source =>
            source.GetSection("MediaHosts").GetChildren().Select(c => (source.Key, Host: (c.Value ?? "").Trim())).Where(e => e.Host.Length > 0));

    /// <summary>Configuration problems that stop start-up: a media host that is not a bare lower-case host name.</summary>
    public static IEnumerable<string> Errors(IConfiguration config) =>
        MediaHostEntries(config).Where(e => !IsBareHost(e.Host)).Select(e => $"Sources:{e.Source}:MediaHosts has an entry that is not a bare lower-case host name: '{e.Host}'.");

    public static string Build(IConfiguration config, bool development)
    {
        var hosts = MediaHostEntries(config).Select(e => e.Host).Where(IsBareHost).Distinct().Order(StringComparer.Ordinal).ToList();
        // A source with a vendor or base address but no listed photo hosts: its photos may come from anywhere over https.
        var anyHttps = config.GetSection("Sources").GetChildren().Any(source =>
            !source.GetSection("MediaHosts").GetChildren().Any(c => !string.IsNullOrWhiteSpace(c.Value))
            && (!string.IsNullOrWhiteSpace(source["BaseUrl"]) || !string.IsNullOrWhiteSpace(source["Vendor"])));
        var images = "'self'" + (anyHttps ? " https:" : string.Concat(hosts.Select(h => " https://" + h)));
        var connect = "'self'" + (development ? " ws: wss:" : "");
        return $"default-src 'self'; script-src 'self'; style-src 'self'; img-src {images}; font-src 'self'; connect-src {connect}; frame-src https://www.openstreetmap.org; form-action 'self'; base-uri 'self'; frame-ancestors 'none'; object-src 'none'";
    }
}

public static class SecurityHeaders
{
    public const string CspModeKey = "Security:CspMode", HstsDaysKey = "Security:HstsDays";
    public const int DefaultHstsDays = 30, MaxHstsDays = 730;
    public const string PermissionsPolicy = "camera=(), geolocation=(), microphone=(), payment=(), usb=()";

    public static int HstsDays(IConfiguration config) => config.GetValue(HstsDaysKey, DefaultHstsDays);

    /// <summary>Start-up failures for the security settings.</summary>
    public static IEnumerable<string> Errors(IConfiguration config)
    {
        foreach (var error in ContentSecurityPolicy.Errors(config)) yield return error;
        var days = HstsDays(config);
        if (days is < 1 or > MaxHstsDays) yield return $"{HstsDaysKey} must be between 1 and {MaxHstsDays}.";
    }

    /// <summary>The response headers every answer carries (L16 4.1, D1.2). Registered before the redirects so a 308 carries them too; decided when the response starts.</summary>
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                var config = context.RequestServices.GetRequiredService<IConfiguration>();
                headers["X-Content-Type-Options"] = "nosniff";
                headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
                headers["X-Frame-Options"] = "DENY";
                headers["Permissions-Policy"] = PermissionsPolicy;
                headers["Cross-Origin-Opener-Policy"] = "same-origin";

                var mode = (config[CspModeKey] ?? "enforce").Trim().ToLowerInvariant();
                if (mode != "off")
                {
                    var policy = ContentSecurityPolicy.Build(config, context.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment());
                    headers[mode == "report" ? "Content-Security-Policy-Report-Only" : "Content-Security-Policy"] = policy;
                }

                // A proxy must not rewrite the HTML (it would break the policy and the pages).
                if (context.Response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true)
                {
                    var current = headers.CacheControl.ToString();
                    if (current.Length == 0) headers.CacheControl = "no-cache, no-transform";
                    else if (!current.Contains("no-transform", StringComparison.OrdinalIgnoreCase)) headers.CacheControl = current + ", no-transform";
                }
                return Task.CompletedTask;
            });
            await next(context);
        });
}
