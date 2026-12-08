using ListingSearch.Web.Common;
using ListingSearch.Web.Data;
using ListingSearch.Web.Listings;
using ListingSearch.Web.Tenancy;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Untracked per-machine/per-server secrets. Loaded last so it wins.
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);

builder.Services.AddOptions<TenancyOptions>().BindConfiguration("Tenancy");
builder.Services.AddOptions<AdminOptions>().BindConfiguration("Admin");

builder.Services.AddDbContextFactory<SearchDbContext>((sp, options) =>
    options.UseSqlServer(sp.GetRequiredService<IConfiguration>().GetConnectionString("Default")));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<MediaStore>();
builder.Services.AddSingleton<Seeder>();
builder.Services.AddSingleton<IListingProvider, SampleListingProvider>();
builder.Services.AddSingleton<ListingSyncService>();
builder.Services.AddHostedService<ListingSyncBackgroundService>();
builder.Services.AddSingleton<TenantResolver>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<TenantAccessor>();
builder.Services.AddScoped<TenantUrls>();
builder.Services.AddScoped<TenantSources>();
builder.Services.AddScoped<ListingSearchService>();
builder.Services.AddScoped<ListingDetailService>();
builder.Services.AddSingleton<IndexingPolicy>();

builder.Services.AddRazorComponents();
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database");

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    await using var scope = app.Services.CreateAsyncScope();
    var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<SearchDbContext>>();
    await using var db = await factory.CreateDbContextAsync();
    await db.Database.MigrateAsync();
}
await app.Services.GetRequiredService<Seeder>().RunAsync();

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
