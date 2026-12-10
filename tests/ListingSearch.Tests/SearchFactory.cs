using ListingSearch.Web.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ListingSearch.Tests;

/// <summary>Runs the app as Development against its own throwaway LocalDB database, dropped on dispose.</summary>
public class SearchFactory : WebApplicationFactory<Program>
{
    public string DatabaseName { get; } = "ListingSearch_t_" + Guid.NewGuid().ToString("N");
    public string ConnectionString => TestDb.ConnectionStringFor(DatabaseName);

    private readonly string _mediaPath = Path.Combine(Path.GetTempPath(), "ls-media-" + Guid.NewGuid().ToString("N"));

    protected virtual IDictionary<string, string?> Settings => new Dictionary<string, string?>
    {
        // The background sync would race the tests; sync tests drive the service directly.
        ["Sync:BackgroundEnabled"] = "false",
        ["Internal:JobToken"] = TestToken,
        // Lead delivery and the rate limits would race or trip the tests; the lead tests turn them on themselves.
        ["Leads:Worker:Enabled"] = "false",
        ["Leads:RateLimit:Permits"] = "1000",
        ["RateLimit:SearchPerMinute"] = "100000",
        ["RateLimit:ListingPerMinute"] = "100000",
        ["RateLimit:SitemapPerMinute"] = "100000"
    };

    /// <summary>A recognisable fake token, 40 characters. Not a credential.</summary>
    public const string TestToken = "test-job-token-0123456789-abcdefghijklmnop";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, config) =>
        {
            var all = new Dictionary<string, string?>(Settings) { ["ConnectionStrings:Default"] = ConnectionString, ["Media:Path"] = _mediaPath };
            config.AddInMemoryCollection(all);
        });
    }

    /// <summary>A client whose requests carry the given host. <paramref name="settings"/> override configuration for a separate host on the same database.</summary>
    public HttpClient ClientFor(string host, IDictionary<string, string?>? settings = null)
    {
        var factory = settings is null
            ? this
            : WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(settings)));
        return factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"http://{host}"), AllowAutoRedirect = false });
    }

    public async Task<int> AddTenantAsync(string key, string name, TenantStatus status = TenantStatus.Active, params string[] hosts)
    {
        var factory = Services.GetRequiredService<IDbContextFactory<SearchDbContext>>();
        await using var db = await factory.CreateUnscopedAsync();
        var tenant = new Tenant { Key = key, Name = name, Status = status };
        for (var i = 0; i < hosts.Length; i++) tenant.Domains.Add(new TenantDomain { Host = hosts[i], IsPrimary = i == 0 });
        db.Tenants.Add(tenant);
        await db.SaveChangesAsync();
        return tenant.Id;
    }

    public async Task<T> WithDbAsync<T>(Func<SearchDbContext, Task<T>> work)
    {
        var factory = Services.GetRequiredService<IDbContextFactory<SearchDbContext>>();
        await using var db = await factory.CreateUnscopedAsync();
        return await work(db);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        TestDb.Drop(DatabaseName);
        if (Directory.Exists(_mediaPath)) Directory.Delete(_mediaPath, true);
    }

    /// <summary>Settings that turn the development conveniences off, as in a deployed host.</summary>
    public static Dictionary<string, string?> Deployed(string? platformHost = null, string? adminHost = null) => new()
    {
        ["Tenancy:AllowAccountQuery"] = "false",
        ["Tenancy:DefaultAccountKey"] = "",
        ["Tenancy:PlatformHosts:0"] = platformHost ?? "",
        ["Admin:Hosts:0"] = adminHost ?? ""
    };
}
