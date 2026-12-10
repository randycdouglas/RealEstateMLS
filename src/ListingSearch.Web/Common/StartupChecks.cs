using System.Text.RegularExpressions;
using ListingSearch.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Web.Common;

// Origin: adapted from BeautifulDayRealty src/BeautifulDay.Web/Common/StartupChecks.cs at commit 342e38c (copied once, architecture 1.2). Owned here;
// the canonical-origin and redirect-host checks are replaced by the tenancy checks of D1.3.

/// <summary>
/// Run outside Development before the app accepts requests (D1.3). Collects every failure, logs one Critical entry and throws
/// <see cref="InvalidOperationException"/> whose message begins <c>Startup checks failed:</c>. Messages name the key or folder
/// and never contain a connection string, password or token.
/// </summary>
public static partial class StartupChecks
{
    public const string Prefix = "Startup checks failed:";

    /// <summary>A bare, lower-case DNS host name: no scheme, port, path, space or upper-case letter.</summary>
    [GeneratedRegex(@"^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)*$")]
    private static partial Regex HostPattern();

    public static async Task RunAsync(IServiceProvider services, IConfiguration config, IHostEnvironment env, ILogger logger)
    {
        var failures = Configuration(config, env, services.GetRequiredService<TrustedProxies>());
        failures.AddRange(await DatabaseAsync(services));

        if (string.IsNullOrWhiteSpace(config["Internal:JobToken"]))
            logger.LogWarning("Internal:JobToken is blank; /internal/diag and the internal jobs are disabled.");
        if (!string.IsNullOrWhiteSpace(config["Internal:SettingsToken"]) && config["Internal:SettingsToken"]!.Length < InternalEndpoints.MinimumTokenLength)
            logger.LogWarning("Internal:SettingsToken is shorter than {Minimum} characters; the listing-area endpoints will not accept it.", InternalEndpoints.MinimumTokenLength);
        if (string.IsNullOrWhiteSpace(config["Cutover:Tenant"]) != string.IsNullOrWhiteSpace(config["Cutover:Source"]))
            logger.LogWarning("Only one of Cutover:Tenant and Cutover:Source is set; the feed switch-over is off until both are.");
        foreach (var source in config.GetSection("Sources").GetChildren())
        {
            var token = source["AccessToken"];
            if (!string.IsNullOrEmpty(token) && token.Length < 20)
                logger.LogWarning("Sources:{Code}:AccessToken is shorter than 20 characters.", source.Key);
        }
        foreach (var tenant in config.GetSection("Leads").GetChildren().Where(c => c.Key is not ("RateLimit" or "Worker")))
        {
            var url = tenant["IntakeUrl"];
            if (string.IsNullOrWhiteSpace(url)) continue;
            if (!Leads.LeadDelivery.IsHttpsUrl(url.Trim()))
                logger.LogWarning("Leads:{Tenant}:IntakeUrl is not an absolute https address; inquiry forms are off for that tenant.", tenant.Key);
            else if ((tenant["Token"] ?? "").Trim().Length < Leads.LeadDelivery.MinimumTokenLength)
                logger.LogWarning("Leads:{Tenant}:IntakeUrl is set but Leads:{Tenant}:Token is missing or shorter than {Minimum} characters; inquiry forms are off for that tenant.", tenant.Key, tenant.Key, Leads.LeadDelivery.MinimumTokenLength);
        }
        if (failures.Count == 0) return;

        var message = Prefix + string.Concat(failures.Select(f => Environment.NewLine + "- " + f));
        logger.LogCritical("{Message}", message);
        throw new InvalidOperationException(message);
    }

    /// <summary>Checks 1 to 5 (no database).</summary>
    public static List<string> Configuration(IConfiguration config, IHostEnvironment env, TrustedProxies trusted)
    {
        var failures = new List<string>();

        // 1. Connection string.
        var connection = config.GetConnectionString("Default");
        if (string.IsNullOrWhiteSpace(connection)) failures.Add("ConnectionStrings:Default is not set.");
        else if (connection.Contains("REPLACE", StringComparison.OrdinalIgnoreCase)) failures.Add("ConnectionStrings:Default still holds a REPLACE placeholder.");
        else if (connection.Contains("(localdb)", StringComparison.OrdinalIgnoreCase)) failures.Add("ConnectionStrings:Default names (localdb); set the hosting database in the server's appsettings.Local.json.");

        // 2. Hosts.
        var adminHosts = Entries(config, "Admin:Hosts");
        var platformHosts = Entries(config, "Tenancy:PlatformHosts");
        var tenantHosts = config.GetSection("Seed:TenantDomains").GetChildren()
            .SelectMany(tenant => tenant.GetChildren().Select(c => (Key: $"Seed:TenantDomains:{tenant.Key}", Value: (c.Value ?? "").Trim())))
            .Where(e => e.Value.Length > 0).ToList();
        if (adminHosts.Count == 0) failures.Add("Admin:Hosts has no entry.");
        foreach (var host in adminHosts.Where(h => !HostPattern().IsMatch(h))) failures.Add($"Admin:Hosts has an entry that is not a bare lower-case host name: '{host}'.");
        foreach (var host in platformHosts.Where(h => !HostPattern().IsMatch(h))) failures.Add($"Tenancy:PlatformHosts has an entry that is not a bare lower-case host name: '{host}'.");
        foreach (var (key, host) in tenantHosts.Where(e => !HostPattern().IsMatch(e.Value))) failures.Add($"{key} has an entry that is not a bare lower-case host name: '{host}'.");
        foreach (var host in platformHosts.Where(p => tenantHosts.Any(t => t.Value == p)).Distinct())
            failures.Add($"'{host}' is in both Tenancy:PlatformHosts and Seed:TenantDomains; a host is either a platform host or a tenant host.");

        // 3. Development-only switches must be off.
        if (config.GetValue<bool>("Tenancy:AllowAccountQuery")) failures.Add("Tenancy:AllowAccountQuery must not be true outside Development.");
        if (!string.IsNullOrWhiteSpace(config["Tenancy:DefaultAccountKey"])) failures.Add("Tenancy:DefaultAccountKey must be blank outside Development.");

        // 4. Folders.
        var webRoot = Path.GetFullPath(env is IWebHostEnvironment { WebRootPath: { Length: > 0 } wr } ? wr : Path.Combine(env.ContentRootPath, "wwwroot"));
        var resolved = new Dictionary<string, string>();
        foreach (var key in new[] { SitePaths.KeyPathKey, SitePaths.MediaPathKey })
        {
            var raw = (config[key] ?? "").Trim();
            if (raw.Length == 0) { failures.Add($"{key} is not set."); continue; }
            var folder = SitePaths.Resolve(config, key, env.ContentRootPath)!;
            if (IsInside(folder, webRoot)) { failures.Add($"{key} must not be inside the web root ('{folder}')."); continue; }
            resolved[key] = folder;
        }
        if (resolved.Count == 2 && SamePath(resolved[SitePaths.KeyPathKey], resolved[SitePaths.MediaPathKey]))
        {
            failures.Add($"{SitePaths.KeyPathKey} and {SitePaths.MediaPathKey} must be two different folders.");
        }
        else
        {
            foreach (var (key, folder) in resolved)
                if (!SitePaths.IsWritable(folder)) failures.Add($"{key}: the folder '{folder}' cannot be created or written.");
        }

        // 6. Security headers: photo hosts and the HSTS lifetime.
        failures.AddRange(SecurityHeaders.Errors(config));

        // 5. Forwarded header entries.
        failures.AddRange(trusted.Errors);
        return failures;
    }

    /// <summary>Check 6: the database answers and has no pending migration.</summary>
    public static async Task<List<string>> DatabaseAsync(IServiceProvider services)
    {
        var failures = new List<string>();
        try
        {
            var factory = services.GetRequiredService<IDbContextFactory<SearchDbContext>>();
            await using var db = await factory.CreateUnscopedAsync();
            if (!await db.Database.CanConnectAsync())
            {
                failures.Add("The database does not answer (ConnectionStrings:Default).");
            }
            else
            {
                var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
                if (pending.Count > 0)
                    failures.Add("The database is behind; pending migrations: " + string.Join(", ", pending) + ". Import schema.sql (scripts/make-schema.ps1) in the hosting panel.");
            }
        }
        catch (Exception)
        {
            failures.Add("The database does not answer (ConnectionStrings:Default).");
        }
        return failures;
    }

    private static List<string> Entries(IConfiguration config, string key) =>
        config.GetSection(key).GetChildren().Select(c => (c.Value ?? "").Trim()).Where(v => v.Length > 0).ToList();

    private static string Slashed(string path) => path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

    private static bool SamePath(string a, string b) => string.Equals(Slashed(a), Slashed(b), StringComparison.OrdinalIgnoreCase);

    private static bool IsInside(string folder, string parent) => Slashed(folder).StartsWith(Slashed(parent), StringComparison.OrdinalIgnoreCase);
}
