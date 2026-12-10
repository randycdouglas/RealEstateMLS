using ListingSearch.Web.Common;
using ListingSearch.Web.Data;
using ListingSearch.Web.Listings;
using ListingSearch.Web.Listings.Reso;
using ListingSearch.Web.Tenancy;
using ListingSearch.Web.Common.Leads;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.HttpsPolicy;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Untracked per-machine/per-server secrets (connection string, job token, later admin, mail and feed tokens). Loaded last so it wins; never published.
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);

// Development-only probe of the Spark feed (BUILD_SLICES L17 step 1): scripts/run-spark-probe.ps1. Runs instead of the web host and exits.
if (args.Length > 0 && args[0] == SparkProbe.Command)
{
    Environment.ExitCode = await SparkProbe.RunAsync(builder.Configuration, builder.Environment, args, Console.Out);
    return;
}

builder.Services.AddOptions<TenancyOptions>().BindConfiguration("Tenancy");
builder.Services.AddOptions<AdminOptions>().BindConfiguration("Admin");

builder.Services.AddDbContextFactory<SearchDbContext>((sp, options) =>
    options.UseSqlServer(sp.GetRequiredService<IConfiguration>().GetConnectionString("Default")));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<MediaStore>();
builder.Services.AddSingleton<Seeder>();
builder.Services.AddSingleton<IListingProvider, SampleListingProvider>();
builder.Services.AddHttpClient(ResoWebApiProvider.HttpClientName, c =>
{
    c.Timeout = ResoVendorProfile.Spark.Timeout;
    c.DefaultRequestHeaders.UserAgent.ParseAdd(ResoVendorProfile.Spark.UserAgent);
});
builder.Services.AddSingleton<IListingProvider, ResoWebApiProvider>();
builder.Services.AddSingleton<ListingSyncService>();
builder.Services.AddSingleton<SourceCutover>();
builder.Services.AddHostedService<ListingSyncBackgroundService>();
builder.Services.AddSingleton<TenantResolver>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<TenantAccessor>();
builder.Services.AddScoped<TenantUrls>();
builder.Services.AddScoped<TenantSources>();
builder.Services.AddScoped<ListingSearchService>();
builder.Services.AddScoped<ListingDetailService>();
builder.Services.AddSingleton<IndexingPolicy>();
builder.Services.AddSingleton<TrustedProxies>();

// Listing inquiries (L8): saved first, delivered to the brokerage's own site with retry.
builder.Services.AddSingleton<LeadFormToken>();
builder.Services.AddSingleton<LeadDelivery>();
builder.Services.AddHttpClient(HttpLeadSender.HttpClientName, c =>
{
    c.Timeout = TimeSpan.FromSeconds(30);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("ListingSearch/1.0");
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton<ILeadSender, HttpLeadSender>();
builder.Services.AddSingleton<LogLeadSender>();
builder.Services.AddSingleton<LeadDrainer>();
builder.Services.AddHostedService<LeadDeliveryWorker>();
builder.Services.AddSiteRateLimiter();
builder.Services.AddMemoryCache();
builder.Services.AddScoped<SiteMap>();

builder.Services.AddRazorComponents();
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database");

// Proxy trust (D1.2): nothing is trusted by default; only the configured networks and addresses. X-Forwarded-For and X-Forwarded-Host are never used.
builder.Services.AddOptions<ForwardedHeadersOptions>().Configure<TrustedProxies>((o, trusted) =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedProto;
    o.ForwardLimit = 1;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
    foreach (var network in trusted.Networks) o.KnownIPNetworks.Add(network);
    foreach (var proxy in trusted.Proxies) o.KnownProxies.Add(proxy);
});
builder.Services.AddHttpsRedirection(o =>
{
    o.HttpsPort = 443;
    o.RedirectStatusCode = StatusCodes.Status308PermanentRedirect;
});
builder.Services.AddHsts(o =>
{
    o.MaxAge = TimeSpan.FromDays(SecurityHeaders.DefaultHstsDays);
    o.IncludeSubDomains = false;
    o.Preload = false;
});

builder.Services.AddOptions<HstsOptions>().Configure<IConfiguration>((o, c) => o.MaxAge = TimeSpan.FromDays(Math.Clamp(SecurityHeaders.HstsDays(c), 1, SecurityHeaders.MaxHstsDays)));

// Data protection keys persist to a folder when one is configured (D1.3); no key encryption at rest.
builder.Services.AddDataProtection().SetApplicationName("ListingSearch.Web");
builder.Services.AddOptions<KeyManagementOptions>().Configure<IConfiguration, IHostEnvironment, ILoggerFactory>((o, config, env, loggers) =>
{
    var folder = SitePaths.Resolve(config, SitePaths.KeyPathKey, env.ContentRootPath);
    if (folder is not null)
    {
        Directory.CreateDirectory(folder);
        o.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(folder), loggers);
    }
});

var app = builder.Build();
var config = app.Configuration;

// Only Development calls Migrate(); elsewhere the schema comes from the imported script and the start-up checks refuse a database that is behind (D1.1).
if (app.Environment.IsDevelopment())
{
    await using var scope = app.Services.CreateAsyncScope();
    var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<SearchDbContext>>();
    await using var db = await factory.CreateDbContextAsync();
    await db.Database.MigrateAsync();
}
else
{
    await StartupChecks.RunAsync(app.Services, config, app.Environment, app.Logger);
}
await app.Services.GetRequiredService<Seeder>().RunAsync();

// Order (D1.2): forwarded headers, indexing and security headers (before the redirects so they carry them), HTTPS redirection, HSTS,
// exception handler and status pages, tenant resolution, antiforgery, endpoints.
if (!app.Services.GetRequiredService<TrustedProxies>().IsEmpty) app.UseForwardedHeaders();
app.UseIndexingHeader();
app.UseSecurityHeaders();
if (!app.Environment.IsDevelopment())
{
    if (config.GetValue("Security:HttpsRedirect", true)) app.UseHttpsRedirection();
    if (config.GetValue("Security:Hsts", true)) app.UseHsts();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler(errors => errors.Run(async ctx =>
    {
        ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
        ctx.Response.ContentType = "text/plain; charset=utf-8";
        await ctx.Response.WriteAsync("Something went wrong");
    }));
}
// An unmatched request is re-executed as /not-found, which TenantMiddleware answers with the branded page (tenant known) or plain text.
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseMiddleware<TenantMiddleware>();

// Body-size cap for inquiry posts (L8): 64 KB.
app.Use(async (context, next) =>
{
    if (RateLimits.IsInquiryPost(context.Request) && context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        limit.MaxRequestBodySize = 64 * 1024;
    await next(context);
});
app.UseRateLimiter();
app.UseAntiforgery();

// A failed antiforgery check on an inquiry post answers a bare 400, so the status page shows the friendly "form could not be sent" copy (BDR S6 L-12).
app.Use(async (context, next) =>
{
    // No inquiry form exists for a tenant that has no intake URL and token, so a post to it is an ordinary 404.
    if (RateLimits.IsInquiryPost(context.Request)
        && context.Items[ListingSearch.Web.Tenancy.TenantContext.ItemKey] is ListingSearch.Web.Tenancy.TenantContext { Tenant: { } inquiryTenant }
        && !context.RequestServices.GetRequiredService<LeadDelivery>().IsConfigured(inquiryTenant.Key))
    {
        context.Features.Set<IAntiforgeryValidationFeature>(null);
        context.Features.Set<IFormFeature>(null);
        context.Request.Method = HttpMethods.Get;
        context.Request.ContentType = null;
        context.Request.ContentLength = null;
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    if (RateLimits.IsInquiryPost(context.Request) && context.Features.Get<IAntiforgeryValidationFeature>() is { IsValid: false })
    {
        // The status page re-executes /not-found; make that a plain GET so the antiforgery middleware and the form do not run again.
        context.Features.Set<IAntiforgeryValidationFeature>(null);
        context.Features.Set<IFormFeature>(null);
        context.Request.Method = HttpMethods.Get;
        context.Request.ContentType = null;
        context.Request.ContentLength = null;
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }
    await next(context);
});

app.MapStaticAssets();
app.MapHealthChecks("/healthz");
app.MapSiteEndpoints();
app.MapInternalEndpoints();
app.MapRazorComponents<ListingSearch.Web.Components.App>();

app.Run();

public partial class Program;
