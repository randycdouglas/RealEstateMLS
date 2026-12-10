using System.Net;
using ListingSearch.Web.Data;
using ListingSearch.Web.Listings;
using ListingSearch.Web.Listings.Reso;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ListingSearch.Tests;

/// <summary>
/// Runs the app as Production (architecture section 6): the tracked <c>appsettings.Production.json</c> as shipped, a database migrated by this class before the host starts,
/// key and media folders in a temporary directory, a known job token, and base address <c>https://search.beautifuldayrealty.com</c>. TestServer has no remote address,
/// so a startup filter supplies one from the test-only header <see cref="RemoteHeader"/>.
/// </summary>
public sealed class ProductionSearchFactory : WebApplicationFactory<Program>
{
    public const string TenantHost = "search.beautifuldayrealty.com";
    public const string AdminHost = "search-admin.beautifuldayrealty.com";
    public const string RemoteHeader = "X-Test-Remote";
    /// <summary>An address inside Cloudflare's published ranges.</summary>
    public const string CloudflareAddress = "104.16.0.1";

    public string DatabaseName { get; }
    /// <summary>Reaches LocalDB by its named pipe: the app refuses a connection string that names (localdb), as it must on a real host.</summary>
    public string ConnectionString => PipeConnectionString(DatabaseName);

    private static readonly Lazy<string> Pipe = new(() =>
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("sqllocaldb", "start MSSQLLocalDB") { RedirectStandardOutput = true, UseShellExecute = false })!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        using var info = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("sqllocaldb", "info MSSQLLocalDB") { RedirectStandardOutput = true, UseShellExecute = false })!;
        var text = info.StandardOutput.ReadToEnd();
        info.WaitForExit();
        var line = text.Split('\n').First(l => l.Contains("pipe name", StringComparison.OrdinalIgnoreCase));
        return line[(line.IndexOf(':') + 1)..].Trim();
    });

    public static string PipeConnectionString(string database) =>
        $"Server={Pipe.Value};Database={database};Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=true";
    public string KeyPath { get; }
    public string MediaPath { get; }

    private readonly bool _ownsDatabase;
    private readonly bool _ownsFolders;
    private readonly IDictionary<string, string?> _overrides;
    private readonly HttpMessageHandler? _feed;

    /// <param name="overrides">Applied last, so a test can break one setting (or set it to blank).</param>
    /// <param name="existingDatabase">A database left by an earlier factory (a restart); not created, not dropped.</param>
    /// <param name="migrateTo">A migration id to stop at (a database that is behind); null migrates fully.</param>
    /// <param name="prepareDatabase">False leaves the database absent (a database that does not answer).</param>
    /// <param name="feed">Replaces the network handler of the feed client and removes the provider's pacing delays, so a test can run the real sync against fixtures.</param>
    public ProductionSearchFactory(IDictionary<string, string?>? overrides = null, string? existingDatabase = null, string? migrateTo = null,
        bool prepareDatabase = true, string? keyPath = null, string? mediaPath = null, HttpMessageHandler? feed = null)
    {
        _feed = feed;
        _overrides = overrides ?? new Dictionary<string, string?>();
        _ownsDatabase = existingDatabase is null;
        DatabaseName = existingDatabase ?? "ListingSearch_t_" + Guid.NewGuid().ToString("N");
        var temp = Path.Combine(Path.GetTempPath(), "ls-prod-" + Guid.NewGuid().ToString("N"));
        _ownsFolders = keyPath is null && mediaPath is null;
        KeyPath = keyPath ?? Path.Combine(temp, "keys");
        MediaPath = mediaPath ?? Path.Combine(temp, "media");

        if (_ownsDatabase && prepareDatabase)
        {
            var options = new DbContextOptionsBuilder<SearchDbContext>().UseSqlServer(ConnectionString).Options;
            using var db = new SearchDbContext(options);
            if (migrateTo is null) db.Database.Migrate();
            else db.GetService<IMigrator>().Migrate(migrateTo);
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        builder.ConfigureServices(services => services.AddSingleton<IStartupFilter, RemoteAddressFilter>());
        if (_feed is not null)
            builder.ConfigureTestServices(services =>
            {
                services.AddHttpClient(ResoWebApiProvider.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _feed);
                foreach (var descriptor in services.Where(d => d.ServiceType == typeof(IListingProvider) && d.ImplementationType == typeof(ResoWebApiProvider)).ToList()) services.Remove(descriptor);
                services.AddSingleton<IListingProvider>(sp => new ResoWebApiProvider(sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<IConfiguration>(),
                    TimeProvider.System, sp.GetRequiredService<ILogger<ResoWebApiProvider>>(), (_, _) => Task.CompletedTask));
            });
        builder.ConfigureAppConfiguration((_, config) =>
        {
            var all = new Dictionary<string, string?>
            {
                // The background sync would race the tests; sync tests drive the endpoint.
                ["Sync:BackgroundEnabled"] = "false",
                ["Internal:JobToken"] = SearchFactory.TestToken,
                ["Leads:Worker:Enabled"] = "false",
                ["Leads:RateLimit:Permits"] = "1000",
                ["RateLimit:SearchPerMinute"] = "100000",
                ["RateLimit:ListingPerMinute"] = "100000",
                ["RateLimit:SitemapPerMinute"] = "100000",
                ["ConnectionStrings:Default"] = ConnectionString + ";Connect Timeout=5",
                ["DataProtection:KeyPath"] = KeyPath,
                ["Media:Path"] = MediaPath
            };
            foreach (var (key, value) in _overrides) all[key] = value;
            config.AddInMemoryCollection(all);
        });
    }

    /// <summary>A client for <paramref name="host"/> over https (or http), optionally arriving from <paramref name="remote"/>.</summary>
    public HttpClient ClientFor(string host = TenantHost, string? remote = null, bool https = true, IDictionary<string, string?>? settings = null)
    {
        var factory = settings is null ? this : WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(settings)));
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri($"{(https ? "https" : "http")}://{host}"),
            AllowAutoRedirect = false
        });
        if (remote is not null) client.DefaultRequestHeaders.Add(RemoteHeader, remote);
        return client;
    }

    /// <summary>Runs the sample sync through the token-protected endpoint, as the owner would.</summary>
    public async Task SyncAsync(HttpClient? client = null)
    {
        client ??= ClientFor();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/internal/run/sync");
        request.Headers.Add("X-Internal-Token", SearchFactory.TestToken);
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    public async Task<string> DiagAsync(HttpClient client)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/internal/diag");
        request.Headers.Add("X-Internal-Token", SearchFactory.TestToken);
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    public async Task<T> WithDbAsync<T>(Func<SearchDbContext, Task<T>> work)
    {
        var factory = Services.GetRequiredService<IDbContextFactory<SearchDbContext>>();
        await using var db = await factory.CreateUnscopedAsync();
        return await work(db);
    }

    /// <summary>Starts the host, returning the exception that stopped it (null when it started).</summary>
    public string? StartupFailure()
    {
        try
        {
            _ = Server;
            return null;
        }
        catch (Exception ex)
        {
            for (var e = (Exception?)ex; e is not null; e = e.InnerException)
                if (e.Message.StartsWith("Startup checks failed:", StringComparison.Ordinal)) return e.Message;
            throw;
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        Microsoft.Data.SqlClient.SqlConnection.ClearAllPools();
        if (_ownsDatabase) TestDb.Drop(DatabaseName);
        if (_ownsFolders)
        {
            var root = Path.GetDirectoryName(KeyPath)!;
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    private sealed class RemoteAddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (context.Request.Headers.TryGetValue(RemoteHeader, out var value) && IPAddress.TryParse(value.ToString(), out var ip))
                    context.Connection.RemoteIpAddress = ip;
                return nextMiddleware(context);
            });
            next(app);
        };
    }
}
