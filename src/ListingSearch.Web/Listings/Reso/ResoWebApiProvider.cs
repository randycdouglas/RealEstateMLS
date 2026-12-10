using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using ListingSearch.Web.Data;

namespace ListingSearch.Web.Listings.Reso;

/// <summary>
/// The RESO Web API provider (LS 5.5; first vendor profile: Spark / ROAM MLS). Replicates into the local tables through the ordinary sync pipeline:
/// two-ended windows, no <c>$orderby</c>, paging by the feed's own next link, a request budget with spacing and a daily cap, retries that honor <c>Retry-After</c>,
/// masked values read as absent. It knows nothing about EF, tenants or pages (LS 5.2).
/// <para>The access token comes from <c>Sources:{code}:AccessToken</c> (user-secrets in development, the server's <c>appsettings.Local.json</c> in production) and is
/// used for exactly one thing: the <c>Authorization</c> header of a request to the configured vendor host. It is never logged, never part of an exception message, and
/// never sent to another host (a next link that leaves the vendor's host is refused).</para>
/// </summary>
public sealed class ResoWebApiProvider(
    IHttpClientFactory httpClients, IConfiguration config, TimeProvider time, ILogger<ResoWebApiProvider> log,
    Func<TimeSpan, CancellationToken, Task>? delay = null) : IListingProvider, IFeedRequestMeter
{
    /// <summary>The named <see cref="HttpClient"/>: 100-second timeout and a descriptive user agent, no credentials in its defaults.</summary>
    public const string HttpClientName = "reso-feed";

    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? ((span, ct) => Task.Delay(span, ct));
    private readonly ConcurrentDictionary<string, int> _requests = new();
    private DateTime _lastRequestUtc = DateTime.MinValue;
    private readonly object _pace = new();

    public ListingProviderKind Kind => ListingProviderKind.ResoWebApi;

    /// <summary>Requests made for the source since the last call (key and open-house streams included), then reset: <c>SyncRun.Requests</c> (LS 5.5).</summary>
    public int TakeRequests(string sourceCode) => _requests.TryRemove(sourceCode, out var count) ? count : 0;

    // ---- IListingProvider ----

    public async IAsyncEnumerable<ListingBatch> FetchChangedAsync(ListingSourceInfo source, DateTime? modifiedFromUtc, DateTime modifiedToUtc, [EnumeratorCancellation] CancellationToken ct)
    {
        var feed = FeedFor(source);
        _requests[source.Code] = 0;   // a pass starts with this stream
        IReadOnlyList<string> fields = feed.LeaseFrequencyField is { } leaseField ? [.. ResoRequests.PropertyFields, leaseField] : ResoRequests.PropertyFields;
        var url = ResoRequests.ChangedListings(feed.Profile, feed.BaseUrl, fields, modifiedFromUtc, modifiedToUtc, ListingFilter(feed, source), feed.PageSize);
        var area = new HashSet<string>((source.CountiesOrParishes ?? []).Select(n => n.Trim()), StringComparer.OrdinalIgnoreCase);
        var droppedHosts = new SortedSet<string>(StringComparer.Ordinal);
        while (url is not null)
        {
            var before = _requests.GetValueOrDefault(source.Code);
            using var page = await GetJsonAsync(feed, source, url, ct);
            var listings = new List<ListingRecord>();
            var skipped = 0;
            var excluded = 0;
            var outOfArea = 0;
            foreach (var property in Records(page.RootElement))
            {
                var result = ResoListingMapper.MapListing(feed.Profile, property, feed.MediaHosts, feed.LeaseFrequencyField);
                if (result.Record is not { } record) { skipped++; continue; }
                if (record.PropertyType is { } type && feed.ExcludedTypes.Contains(type)) { excluded++; continue; }
                if (area.Count > 0 && (record.CountyOrParish is null || !area.Contains(record.CountyOrParish.Trim()))) { outOfArea++; continue; }
                foreach (var host in result.DroppedMediaHosts) droppedHosts.Add(host);
                listings.Add(record);
            }
            url = NextLink(feed, page.RootElement);
            yield return new ListingBatch(listings, _requests.GetValueOrDefault(source.Code) - before, skipped, excluded, outOfArea);
        }
        if (droppedHosts.Count > 0)
            log.LogWarning("Feed {Source}: photos on hosts outside Sources:{Source}:MediaHosts were left out: {Hosts}.", source.Code, source.Code, string.Join(", ", droppedHosts.Order(StringComparer.Ordinal)));
    }

    public async IAsyncEnumerable<string> FetchCurrentKeysAsync(ListingSourceInfo source, [EnumeratorCancellation] CancellationToken ct)
    {
        var feed = FeedFor(source);
        string? url = ResoRequests.CurrentKeys(feed.Profile, feed.BaseUrl, ListingFilter(feed, source));
        while (url is not null)
        {
            using var page = await GetJsonAsync(feed, source, url, ct);
            var keys = Records(page.RootElement).Select(r => ResoValues.Text(feed.Profile, r, "ListingKey", 64)).Where(k => k is not null).Select(k => k!).ToList();
            url = NextLink(feed, page.RootElement);
            foreach (var key in keys) yield return key;
        }
    }

    public async IAsyncEnumerable<OpenHouseRecord> FetchUpcomingOpenHousesAsync(ListingSourceInfo source, [EnumeratorCancellation] CancellationToken ct)
    {
        var feed = FeedFor(source);
        var zone = ResoValues.Zone(feed.Profile.LocalTimeZoneId);
        var now = time.GetUtcNow().UtcDateTime;
        // The feed's OpenHouseDate is a local calendar date.
        var today = now.Date; // Spark has no OpenHouseDate; filter on start time from midnight UTC, drop ended ones below.
        string? url = ResoRequests.UpcomingOpenHouses(feed.Profile, feed.BaseUrl, today);
        while (url is not null)
        {
            using var page = await GetJsonAsync(feed, source, url, ct);
            var rows = Records(page.RootElement).Select(r => ResoListingMapper.MapOpenHouse(feed.Profile, r, zone)).Where(o => o is not null && o.EndUtc > now).Select(o => o!).ToList();
            url = NextLink(feed, page.RootElement);
            foreach (var row in rows) yield return row;
        }
    }

    // ---- Configuration ----

    private sealed record Feed(ResoVendorProfile Profile, string BaseUrl, Uri BaseUri, string Token, int PageSize, int MaxRequestsPerDay,
        HashSet<string> MediaHosts, HashSet<string> ExcludedTypes, string? LeaseFrequencyField);

    /// <summary>Reads <c>Sources:{code}:*</c>. Every message names a key and never a value.</summary>
    private Feed FeedFor(ListingSourceInfo source)
    {
        var section = config.GetSection("Sources:" + source.Code);
        var vendor = section["Vendor"];
        var profile = ResoVendorProfile.Find(vendor)
            ?? throw new FeedConfigurationException($"Sources:{source.Code}:Vendor is {(string.IsNullOrWhiteSpace(vendor) ? "not set" : "not a vendor this build knows")}.");
        // Fallback of L10-A 2.4 without a redeploy: Sources:{code}:FiltersByCounty = false stops sending the parish clause; the ingest guard still applies.
        if (bool.TryParse(section["FiltersByCounty"], out var byCounty)) profile = profile with { FiltersByCounty = byCounty };
        var token = (section["AccessToken"] ?? "").Trim();
        if (token.Length == 0) throw new FeedConfigurationException($"Sources:{source.Code}:AccessToken is not set.");
        var baseUrl = (section["BaseUrl"] ?? profile.DefaultBaseUrl).Trim();
        if (!baseUrl.EndsWith('/')) baseUrl += "/";
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri) || !IsVendorHost(profile, baseUri))
            throw new FeedConfigurationException($"Sources:{source.Code}:BaseUrl must be an https address on {profile.TrustedHostSuffix}.");
        var pageSize = int.TryParse(section["PageSize"], NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size > 0 ? size : profile.ListingPageSize;
        var daily = int.TryParse(section["MaxRequestsPerDay"], NumberStyles.None, CultureInfo.InvariantCulture, out var cap) && cap > 0 ? cap : profile.DefaultMaxRequestsPerDay;
        return new Feed(profile, baseUrl, baseUri, token, pageSize, daily, List(section, "MediaHosts"), List(section, "ExcludePropertyTypes"), LeaseField(section, source.Code));
    }

    private static HashSet<string> List(IConfigurationSection section, string key) =>
        new(section.GetSection(key).GetChildren().Select(c => (c.Value ?? "").Trim()).Where(v => v.Length > 0), StringComparer.OrdinalIgnoreCase);

    /// <summary><c>Sources:{code}:LeaseFrequencyField</c>: the feed field that says how a rental's price is quoted (L10-R 2.6). Blank or absent switches it off. A name that is not a plain field name is refused.</summary>
    private static string? LeaseField(IConfigurationSection section, string code)
    {
        var name = (section["LeaseFrequencyField"] ?? "").Trim();
        if (name.Length == 0) return null;
        if (name.Length > 120 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
            || ResoRequests.ForbiddenFragments.Any(f => name.Contains(f, StringComparison.OrdinalIgnoreCase)))
            throw new FeedConfigurationException($"Sources:{code}:LeaseFrequencyField is not a field name.");
        return name;
    }

    private static bool IsVendorHost(ResoVendorProfile profile, Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps && (uri.Host.Equals(profile.TrustedHostSuffix, StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith("." + profile.TrustedHostSuffix, StringComparison.OrdinalIgnoreCase));

    /// <summary>Only statuses the source may display are requested, and closed ones only within the sold window (LS 5.5 "Status filter").</summary>
    private string? StatusFilter(Feed feed, ListingSourceInfo source)
    {
        var cutoff = source.SoldDisplayMonths is { } months && source.DisplayableStatuses.Contains("Closed", StringComparer.OrdinalIgnoreCase)
            ? time.GetUtcNow().UtcDateTime.AddMonths(-months).Date : (DateTime?)null;
        return ResoRequests.StatusFilter(source.DisplayableStatuses, cutoff);
    }

    /// <summary>The status filter, and the listing area when the vendor can filter by county (LS 5.5; L10-A).</summary>
    private string? ListingFilter(Feed feed, ListingSourceInfo source) =>
        ResoRequests.And(StatusFilter(feed, source), feed.Profile.FiltersByCounty ? ResoRequests.CountyFilter(source.CountiesOrParishes) : null);

    // ---- Paging ----

    private static IEnumerable<JsonElement> Records(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.Object) : [];

    /// <summary>The feed's own next link (absolute, or relative to the base). A link that leaves the vendor's host is refused: the token goes only to the vendor.</summary>
    private static string? NextLink(Feed feed, JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("@odata.nextLink", out var link) || link.ValueKind != JsonValueKind.String) return null;
        var text = link.GetString();
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!Uri.TryCreate(feed.BaseUri, text, out var next)) throw new FeedException("The feed's next link could not be read.");
        if (!IsVendorHost(feed.Profile, next)) throw new FeedException("The feed's next link points outside the vendor's host and was not followed.");
        return next.AbsoluteUri;
    }

    // ---- Requests: budget, spacing, retries ----

    private async Task<JsonDocument> GetJsonAsync(Feed feed, ListingSourceInfo source, string url, CancellationToken ct)
    {
        var path = new Uri(url).AbsolutePath;
        var attempts = feed.Profile.RetryAttempts + 1;
        string failure = "no attempt was made";
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            await CountAndPaceAsync(feed, source, ct);
            TimeSpan? wait = null;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", feed.Token);
                request.Headers.Accept.ParseAdd("application/json");
                log.LogDebug("Feed {Source}: GET {Path}{Query}", source.Code, path, new Uri(url).Query);
                using var response = await httpClients.CreateClient(HttpClientName).SendAsync(request, ct);
                if (response.IsSuccessStatusCode)
                {
                    var stream = await response.Content.ReadAsStreamAsync(ct);
                    try { return await JsonDocument.ParseAsync(stream, cancellationToken: ct); }
                    catch (JsonException) { throw new FeedException($"The feed's answer for {path} was not JSON."); }
                }
                var status = (int)response.StatusCode;
                if (status is 401 or 403) throw new FeedException($"The feed rejected the access token (HTTP {status}) for {path}.");
                if (status != 429 && status < 500) throw new FeedException($"The feed answered HTTP {status} for {path}.");
                failure = $"HTTP {status}";
                if (status == 429) wait = RetryAfter(response, feed.Profile);
            }
            catch (HttpRequestException ex)
            {
                failure = ex.GetType().Name;
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                failure = "timed out";
            }
            if (attempt == attempts - 1) break;
            var pause = wait ?? TimeSpan.FromTicks(feed.Profile.RetryBaseDelay.Ticks * (1L << attempt));
            log.LogWarning("Feed {Source}: {Failure} for {Path}; retrying in {Seconds:0} s ({Attempt} of {Retries}).", source.Code, failure, path, pause.TotalSeconds, attempt + 1, feed.Profile.RetryAttempts);
            await _delay(pause, ct);
        }
        throw new FeedException($"The feed failed for {path} after {attempts} attempts ({failure}).");
    }

    /// <summary>Counts the request against the day's cap, then waits so a pass stays under the five-minute budget.</summary>
    private async Task CountAndPaceAsync(Feed feed, ListingSourceInfo source, CancellationToken ct)
    {
        var used = source.RequestsToday + _requests.GetValueOrDefault(source.Code);
        if (used >= feed.MaxRequestsPerDay)
            throw new FeedRequestCapException($"The daily request cap of {feed.MaxRequestsPerDay} was reached for {source.Code}; the pass stopped and resumes after midnight UTC.");
        _requests.AddOrUpdate(source.Code, 1, (_, n) => n + 1);

        TimeSpan wait;
        lock (_pace)
        {
            var now = time.GetUtcNow().UtcDateTime;
            var next = _lastRequestUtc == DateTime.MinValue ? now : _lastRequestUtc + feed.Profile.MinRequestSpacing;
            wait = next > now ? next - now : TimeSpan.Zero;
            _lastRequestUtc = now + wait;
        }
        if (wait > TimeSpan.Zero) await _delay(wait, ct);
    }

    /// <summary>Seconds or an HTTP date, kept between one second and five minutes; absent means the ordinary backoff (null).</summary>
    private TimeSpan? RetryAfter(HttpResponseMessage response, ResoVendorProfile profile)
    {
        var header = response.Headers.RetryAfter;
        TimeSpan? value = header?.Delta ?? (header?.Date is { } date ? date - time.GetUtcNow() : null);
        if (value is null) return null;
        return TimeSpan.FromSeconds(Math.Clamp(value.Value.TotalSeconds, 1, 300));
    }
}
