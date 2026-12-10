using ListingSearch.Web.Common;
using ListingSearch.Web.Data;
using ListingSearch.Web.Listings;
using ListingSearch.Web.Listings.Reso;
using ListingSearch.Web.Tenancy;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.HttpOverrides;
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
    o.MaxAge = TimeSpan.FromDays(30);
    o.IncludeSubDomains = false;
    o.Preload = false;
});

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

// Order (D1.2): forwarded headers, indexing header (before the redirects so they carry it), HTTPS redirection, HSTS, static response headers,
// exception handler and status pages, tenant resolution, antiforgery, endpoints.
if (!app.Services.GetRequiredService<TrustedProxies>().IsEmpty) app.UseForwardedHeaders();
app.UseIndexingHeader();
if (!app.Environment.IsDevelopment())
{
    if (config.GetValue("Security:HttpsRedirect", true)) app.UseHttpsRedirection();
    if (config.GetValue("Security:Hsts", true)) app.UseHsts();
}
app.UseStaticResponseHeaders();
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
app.UseAntiforgery();

app.MapStaticAssets();
app.MapHealthChecks("/healthz");
app.MapSiteEndpoints();
app.MapInternalEndpoints();
app.MapRazorComponents<ListingSearch.Web.Components.App>();

app.Run();

public partial class Program;
