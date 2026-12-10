using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ListingSearch.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Web.Common.Leads;

/// <summary>
/// Reads the per-tenant lead settings (L8 design 3.1) on every call, so a change in the server's appsettings.Local.json applies without a restart.
/// A tenant has inquiry forms only while an https intake URL and a token of at least 32 characters are both set.
/// </summary>
public sealed class LeadDelivery(IConfiguration config, IHostEnvironment env)
{
    public const int MinimumTokenLength = 32;
    /// <summary>Development only: the intake URL value that selects the logging sender.</summary>
    public const string LogUrl = "log";

    private static string Section(string tenantKey) => $"Leads:{tenantKey}";

    public string? IntakeUrl(string tenantKey) => Blank(config[Section(tenantKey) + ":IntakeUrl"]);

    public string? Token(string tenantKey) => Blank(config[Section(tenantKey) + ":Token"]);

    public string? PrivacyUrl(string tenantKey)
    {
        var url = Blank(config[Section(tenantKey) + ":PrivacyUrl"]);
        return url is not null && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? url : null;
    }

    public bool UsesLog(string tenantKey) => env.IsDevelopment() && string.Equals(IntakeUrl(tenantKey), LogUrl, StringComparison.OrdinalIgnoreCase);

    public static bool IsHttpsUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0;

    public bool IsConfigured(string tenantKey) =>
        (Token(tenantKey) is { Length: >= MinimumTokenLength }) && (UsesLog(tenantKey) || IsHttpsUrl(IntakeUrl(tenantKey)));

    /// <summary>Tenant keys that have a Leads section with an intake URL, for the start-up warning.</summary>
    public IEnumerable<string> ConfiguredKeys() =>
        config.GetSection("Leads").GetChildren().Where(c => c.Key is not ("RateLimit" or "Worker")).Select(c => c.Key);

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>What the receiving site said, reduced to what the drainer decides on.</summary>
public enum SendOutcome { Delivered, Retry, GiveUp }

public sealed record LeadSendResult(SendOutcome Outcome, string RemoteId, string Error);

public interface ILeadSender
{
    Task<LeadSendResult> SendAsync(string url, string token, string json, CancellationToken ct);
}

/// <summary>Posts the contract body to the tenant's intake URL (LEAD_INTAKE_CONTRACT). Never logs the token or the URL.</summary>
public sealed class HttpLeadSender(IHttpClientFactory clients) : ILeadSender
{
    public const string HttpClientName = "lead-intake";
    public const int MaxResponseBytes = 8 * 1024;

    public async Task<LeadSendResult> SendAsync(string url, string token, string json, CancellationToken ct)
    {
        try
        {
            var client = clients.CreateClient(HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            request.Headers.TryAddWithoutValidation("X-Internal-Token", token);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var body = await ReadLimitedAsync(response, ct);
            var status = (int)response.StatusCode;
            if (response.StatusCode == HttpStatusCode.OK)
            {
                var id = "";
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("id", out var idElement))
                        id = idElement.ValueKind == JsonValueKind.Number ? idElement.GetRawText() : idElement.ValueKind == JsonValueKind.String ? idElement.GetString() ?? "" : "";
                }
                catch (JsonException)
                {
                    // A 200 whose body is not JSON still means the site stored it.
                }
                return new LeadSendResult(SendOutcome.Delivered, Clip(id, 40), "");
            }
            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                var reason = "";
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String) reason = error.GetString() ?? "";
                }
                catch (JsonException)
                {
                    // No reason given.
                }
                return new LeadSendResult(SendOutcome.GiveUp, "", Clip("HTTP 400: " + Plain(reason), 500));
            }
            return new LeadSendResult(SendOutcome.Retry, "", $"HTTP {status}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException)
        {
            return new LeadSendResult(SendOutcome.Retry, "", "Timed out");
        }
        catch (Exception ex)
        {
            // The type only: an exception message can carry the address.
            return new LeadSendResult(SendOutcome.Retry, "", ex.GetType().Name);
        }
    }

    private static async Task<string> ReadLimitedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[MaxResponseBytes];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct);
            if (read == 0) break;
            total += read;
        }
        return Encoding.UTF8.GetString(buffer, 0, total);
    }

    internal static string Plain(string text) => string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c));
    internal static string Clip(string text, int max) => text.Length <= max ? text : text[..max];
}

/// <summary>Development only: records that a lead would have been sent, without any network call.</summary>
public sealed class LogLeadSender(ILogger<LogLeadSender> logger) : ILeadSender
{
    public Task<LeadSendResult> SendAsync(string url, string token, string json, CancellationToken ct)
    {
        logger.LogInformation("Lead intake log sender: {Bytes} bytes would be sent.", json.Length);
        return Task.FromResult(new LeadSendResult(SendOutcome.Delivered, "log", ""));
    }
}

/// <summary>The body of <c>POST {IntakeUrl}</c> (docs/LEAD_INTAKE_CONTRACT.md, version 1).</summary>
public static class LeadPayload
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private sealed record ListingPart(string MlsNumber, string Address, string Price, string Status, bool Rental, string Url);

    private sealed record Body(
        int Version, string SubmissionId, string CreatedUtc, string Tenant, string Request, string Name, string Email, string Phone, string PreferredTime,
        string Message, string ConsentText, string SpamReason, ListingPart Listing);

    public static string Build(Lead lead, string tenantKey)
    {
        var body = new Body(1, lead.SubmissionId.ToString("D"), DateTime.SpecifyKind(lead.CreatedUtc, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"), tenantKey,
            lead.Request == LeadRequest.Showing ? "showing" : "question", lead.Name, lead.Email, lead.Phone, lead.PreferredTime, lead.Message, lead.ConsentText, lead.SpamReason,
            new ListingPart(lead.ListingId, lead.ListingAddress, lead.ListingPrice, lead.ListingStatus, lead.IsRental, lead.ListingUrl));
        return JsonSerializer.Serialize(body, Options);
    }
}

public static class LeadBackoff
{
    public const int MaxAttempts = 8;

    private static readonly TimeSpan[] Steps =
    [
        TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(1),
        TimeSpan.FromHours(3), TimeSpan.FromHours(6), TimeSpan.FromHours(12), TimeSpan.FromHours(24),
    ];

    /// <summary>The wait before the next attempt after <paramref name="attemptsMade"/> attempts, or null when attempts are exhausted (the lead is given up).</summary>
    public static TimeSpan? After(int attemptsMade) => attemptsMade >= MaxAttempts ? null : Steps[Math.Max(attemptsMade, 1) - 1];
}

public sealed record LeadDrainResult(int Sent, int Failed, int Remaining);

// Origin: BeautifulDayRealty src/BeautifulDay.Web/Common/Email/Outbox.cs (OutboxDrainer, OutboxWorker), copied once and owned here; rows are leads, the "send" is the intake POST.

/// <summary>Delivers due leads to their tenant's intake URL. Never creates or changes a lead's content; an unconfigured tenant's leads are left alone and not counted.</summary>
public sealed class LeadDrainer(
    IDbContextFactory<SearchDbContext> factory, LeadDelivery delivery, ILeadSender sender, LogLeadSender logSender, TimeProvider time, ILogger<LeadDrainer> logger)
{
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan KeepDelivered = TimeSpan.FromDays(30), KeepGivenUp = TimeSpan.FromDays(90);

    private readonly SemaphoreSlim signal = new(0, int.MaxValue);

    /// <summary>Wakes the worker (a lead was just saved).</summary>
    public void Signal() => signal.Release();

    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken ct) => signal.WaitAsync(timeout, ct);

    public async Task<LeadDrainResult> DrainAsync(int max = 10, CancellationToken ct = default)
    {
        var now = time.GetUtcNow().UtcDateTime;
        await using var db = await factory.CreateUnscopedAsync(ct);
        var tenants = await db.Tenants.AsNoTracking().Select(t => new { t.Id, t.Key }).ToListAsync(ct);
        var ready = tenants.Where(t => delivery.IsConfigured(t.Key)).ToDictionary(t => t.Id, t => t.Key);
        if (ready.Count == 0) return new LeadDrainResult(0, 0, 0);
        var readyIds = ready.Keys.ToList();

        var due = await db.Leads.AsNoTracking()
            .Where(l => readyIds.Contains(l.TenantId) && l.DeliveredUtc == null && l.FailedUtc == null && l.NextAttemptUtc <= now)
            .OrderBy(l => l.NextAttemptUtc).ThenBy(l => l.Id).Take(max)
            .Select(l => new { l.Id, l.NextAttemptUtc }).ToListAsync(ct);

        int sent = 0, failed = 0;
        foreach (var item in due)
        {
            // Lease: another instance that read the same row loses this update and skips it.
            var leaseUntil = now + Lease;
            var leased = await db.Leads
                .Where(l => l.Id == item.Id && l.NextAttemptUtc == item.NextAttemptUtc && l.DeliveredUtc == null && l.FailedUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.NextAttemptUtc, leaseUntil).SetProperty(l => l.Attempts, l => l.Attempts + 1), ct);
            if (leased == 0) continue;

            var lead = await db.Leads.AsTracking().FirstOrDefaultAsync(l => l.Id == item.Id, ct);
            if (lead is null) continue;
            var tenantKey = ready[lead.TenantId];
            var url = delivery.IntakeUrl(tenantKey)!;
            LeadSendResult result;
            try
            {
                var useLog = delivery.UsesLog(tenantKey);
                result = await (useLog ? logSender : sender).SendAsync(url, delivery.Token(tenantKey)!, LeadPayload.Build(lead, tenantKey), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                result = new LeadSendResult(SendOutcome.Retry, "", ex.GetType().Name);
            }

            var at = time.GetUtcNow().UtcDateTime;
            switch (result.Outcome)
            {
                case SendOutcome.Delivered:
                    lead.DeliveredUtc = at;
                    lead.RemoteId = result.RemoteId;
                    lead.LastError = "";
                    sent++;
                    break;
                case SendOutcome.GiveUp:
                    lead.FailedUtc = at;
                    lead.LastError = result.Error;
                    failed++;
                    logger.LogCritical("Lead {Id} was refused by the intake site and will not be retried.", lead.Id);
                    break;
                default:
                    failed++;
                    lead.LastError = result.Error;
                    var wait = LeadBackoff.After(lead.Attempts);
                    if (wait is null)
                    {
                        lead.FailedUtc = at;
                        logger.LogCritical("Lead {Id} could not be delivered after {Attempts} attempts; it is kept and will not be retried.", lead.Id, lead.Attempts);
                    }
                    else
                    {
                        lead.NextAttemptUtc = at + wait.Value;
                        logger.LogWarning("Lead {Id} (attempt {Attempts}) was not delivered.", lead.Id, lead.Attempts);
                    }
                    break;
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }

        var remaining = await db.Leads.CountAsync(l => readyIds.Contains(l.TenantId) && l.DeliveredUtc == null && l.FailedUtc == null && l.NextAttemptUtc <= now, ct);
        return new LeadDrainResult(sent, failed, remaining);
    }

    /// <summary>Removes delivered leads after 30 days and given-up leads after 90. Returns how many rows went.</summary>
    public async Task<int> CleanupAsync(CancellationToken ct = default)
    {
        var now = time.GetUtcNow().UtcDateTime;
        await using var db = await factory.CreateUnscopedAsync(ct);
        var delivered = now - KeepDelivered;
        var gaveUp = now - KeepGivenUp;
        var removed = await db.Leads.Where(l => (l.DeliveredUtc != null && l.DeliveredUtc < delivered) || (l.FailedUtc != null && l.FailedUtc < gaveUp)).ExecuteDeleteAsync(ct);
        if (removed > 0) logger.LogInformation("Cleanup removed {Count} old leads.", removed);
        return removed;
    }
}

/// <summary>Runs <see cref="LeadDrainer"/> when signalled or every 60 seconds, and once a day removes old leads.</summary>
public sealed class LeadDeliveryWorker(LeadDrainer drainer, IConfiguration config, TimeProvider time, ILogger<LeadDeliveryWorker> logger) : BackgroundService
{
    private DateTime lastCleanup = DateTime.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Leads:Worker:Enabled", true)) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await drainer.WaitAsync(TimeSpan.FromSeconds(60), stoppingToken);
                LeadDrainResult result;
                do
                {
                    result = await drainer.DrainAsync(10, stoppingToken);
                }
                while (result.Sent + result.Failed > 0 && result.Remaining > 0 && !stoppingToken.IsCancellationRequested);
                var now = time.GetUtcNow().UtcDateTime;
                if (lastCleanup == DateTime.MinValue || now - lastCleanup >= TimeSpan.FromHours(24))
                {
                    await drainer.CleanupAsync(stoppingToken);
                    lastCleanup = now;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError("Lead delivery cycle failed: {Type}.", ex.GetType().Name);
            }
        }
    }
}
