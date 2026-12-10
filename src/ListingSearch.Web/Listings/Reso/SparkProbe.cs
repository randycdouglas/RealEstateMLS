using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace ListingSearch.Web.Listings.Reso;

/// <summary>
/// The L17 step 1 probe (BUILD_SLICES L17): a development-only command that makes four read-only requests to the Spark RESO Web API and writes what came back
/// under <c>.local/spark-probe/</c> (git-ignored) with a summary that answers the <b>(confirm)</b> items of LS 5.5.
/// Run it with <c>scripts/run-spark-probe.ps1</c>. It reads <c>Sources:roam:AccessToken</c> from user-secrets, refuses to run without one, refuses outside Development,
/// refuses a base URL outside the vendor's own hosts, and never writes the token anywhere (a response that happens to contain it is redacted before it is saved).
/// Nothing here runs in a deployed host or in a test against the real feed: the tests give it a fake <see cref="HttpMessageHandler"/>.
/// </summary>
public static class SparkProbe
{
    /// <summary>The first command-line argument that selects the probe.</summary>
    public const string Command = "probe-spark";
    public const string TokenKey = "Sources:roam:AccessToken";
    public const string BaseUrlKey = "Sources:roam:BaseUrl";
    public const int MinimumTokenLength = 20;

    /// <param name="repoRoot">Where <c>.local</c> lives; found from the working directory when null.</param>
    /// <returns>0 when the probe ran (even if the feed answered with errors, which are the findings); 2 when it refused to run.</returns>
    public static async Task<int> RunAsync(IConfiguration config, IHostEnvironment env, string[] args, TextWriter console, HttpMessageHandler? handler = null, string? repoRoot = null, TimeProvider? time = null)
    {
        time ??= TimeProvider.System;
        var profile = ResoVendorProfile.Spark;

        if (!env.IsDevelopment())
        {
            console.WriteLine("The Spark probe runs in Development only. Nothing was requested.");
            return 2;
        }
        var token = (config[TokenKey] ?? "").Trim();
        if (token.Length == 0)
        {
            console.WriteLine($"No Spark token is saved ({TokenKey} is not set). Nothing was requested.");
            console.WriteLine("Run scripts/save-spark-token.ps1 first, then run scripts/run-spark-probe.ps1 again.");
            return 2;
        }
        if (token.Length < MinimumTokenLength)
        {
            console.WriteLine($"The saved Spark token is shorter than {MinimumTokenLength} characters, so it cannot be right. Nothing was requested. Run scripts/save-spark-token.ps1 again.");
            return 2;
        }
        var baseUrl = (config[BaseUrlKey] ?? profile.DefaultBaseUrl).Trim();
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri) || baseUri.Scheme != Uri.UriSchemeHttps
            || !(baseUri.Host == profile.TrustedHostSuffix || baseUri.Host.EndsWith("." + profile.TrustedHostSuffix, StringComparison.OrdinalIgnoreCase)))
        {
            console.WriteLine($"{BaseUrlKey} must be an https address on {profile.TrustedHostSuffix}. Nothing was requested.");
            return 2;
        }
        var root = repoRoot ?? FindRepoRoot();
        if (root is null || !IgnoresLocal(root))
        {
            console.WriteLine("Could not find the repository root with .local/ in .gitignore, so there is nowhere safe to write the results. Nothing was requested.");
            return 2;
        }

        var options = ProbeOptions.Parse(args);
        var started = time.GetUtcNow().UtcDateTime;
        var folder = Path.Combine(root, ".local", "spark-probe", started.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(folder);
        var summary = new StringBuilder();
        void Say(string line) { summary.AppendLine(Redact(line, token)); console.WriteLine(Redact(line, token)); }

        Say($"Spark probe, {started:yyyy-MM-dd HH:mm:ss}Z. Base: {baseUri.GetLeftPart(UriPartial.Path)}");
        Say("Four read-only requests. Output folder: " + folder);
        Say("");

        using var http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        http.Timeout = profile.Timeout;
        http.DefaultRequestHeaders.UserAgent.ParseAdd(profile.UserAgent);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // 1. $metadata (XML), then use it to drop requested fields the entity does not have, so one unknown name cannot hide everything else.
        var metadata = await FetchAsync(http, ResoRequests.Metadata(baseUrl), "application/xml", "1-metadata.xml", folder, token, Say);
        var propertyNames = EntityProperties(metadata.Body, "Property");
        var openHouseNames = EntityProperties(metadata.Body, "OpenHouse");
        var requested = ResoRequests.PropertyFields;
        List<string> propertyFields = requested.ToList();
        if (propertyNames is not null)
        {
            var missing = requested.Where(f => !propertyNames.Contains(f)).ToList();
            propertyFields = requested.Where(propertyNames.Contains).ToList();
            Say($"  $metadata: Property has {propertyNames.Count} fields. Requested fields missing from it ({missing.Count}): {(missing.Count == 0 ? "none" : string.Join(", ", missing))}");
            var candidates = ResoRequests.CandidateDetailFields.Where(propertyNames.Contains).ToList();
            Say($"  $metadata: candidate display fields for the Details bag that exist: {(candidates.Count == 0 ? "none" : string.Join(", ", candidates))}");
            var forbidden = propertyNames.Where(n => ResoRequests.ForbiddenFragments.Any(f => n.Contains(f, StringComparison.OrdinalIgnoreCase))).Order().ToList();
            Say($"  $metadata: fields the feed offers that this service never requests ({forbidden.Count}): {string.Join(", ", forbidden)}");
        }
        else if (metadata.Status is >= 200 and < 300)
        {
            Say("  $metadata: no Property entity found; the full requested field list is used.");
        }
        List<string>? openHouseFields = openHouseNames is null ? null : profile.OpenHouseSelect.Split(',').Where(openHouseNames.Contains).ToList();
        if (openHouseNames is not null)
            Say($"  $metadata: OpenHouse has {openHouseNames.Count} fields: {string.Join(", ", openHouseNames.Order())}");
        Say("");

        var statuses = options.Statuses;
        var statusFilter = ResoRequests.StatusFilter(statuses, options.SoldMonths is { } months ? started.AddMonths(-months) : null);
        DateTime? from = options.SinceHours is { } hours ? started.AddHours(-hours) : null;

        // 2. One page of Property, the LS 5.5 request. A first load names only the upper bound; --since-hours adds the lower bound.
        var propertyUrl = ResoRequests.ChangedListings(profile, baseUrl, propertyFields, from, started, statusFilter, profile.ListingPageSize);
        var property = await FetchAsync(http, propertyUrl, "application/json", "2-property-page1.json", folder, token, Say);
        AnalyzeProperty(property, propertyFields, profile.ListingPageSize, from is null ? "first-load form (upper bound only)" : "two-ended window", Say);

        // 3. One page of the key stream.
        var keysUrl = ResoRequests.CurrentKeys(profile, baseUrl, statusFilter);
        var keys = await FetchAsync(http, keysUrl, "application/json", "3-keys-page1.json", folder, token, Say);
        AnalyzeKeys(keys, profile.KeyPageSize, Say);

        // 4. One page of OpenHouse.
        var openHouseUrl = ResoRequests.UpcomingOpenHouses(profile, baseUrl, started.Date, openHouseFields);
        var openHouse = await FetchAsync(http, openHouseUrl, "application/json", "4-openhouse-page1.json", folder, token, Say);
        AnalyzeOpenHouse(openHouse, Say);

        await File.WriteAllTextAsync(Path.Combine(folder, "0-summary.txt"), summary.ToString(), new UTF8Encoding(false));
        console.WriteLine();
        console.WriteLine("Done. Tell Claude \"probe done\". The results are in " + folder);
        return 0;
    }

    // ---- Requests ----

    private sealed record Fetched(int Status, string? ContentType, string Body, int Bytes);

    private static async Task<Fetched> FetchAsync(HttpClient http, string url, string accept, string fileName, string folder, string token, Action<string> say)
    {
        say($"GET {Redact(url, token)}");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd(accept);
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead);
            var bytes = await response.Content.ReadAsByteArrayAsync();
            var body = Redact(Encoding.UTF8.GetString(bytes), token);
            await File.WriteAllTextAsync(Path.Combine(folder, fileName), body, new UTF8Encoding(false));
            say($"  -> {(int)response.StatusCode} {response.ReasonPhrase}, {response.Content.Headers.ContentType?.ToString() ?? "no content type"}, {bytes.Length:N0} bytes, saved as {fileName}");
            foreach (var header in response.Headers.Concat(response.Content.Headers).Where(h => !h.Key.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)))
            {
                if (header.Key.StartsWith("X-", StringComparison.OrdinalIgnoreCase) || header.Key.Contains("Limit", StringComparison.OrdinalIgnoreCase) || header.Key.Equals("Retry-After", StringComparison.OrdinalIgnoreCase))
                    say($"  header {header.Key}: {string.Join(", ", header.Value)}");
            }
            if (!response.IsSuccessStatusCode) say("  The feed refused or failed this request; the body is saved and is itself a finding.");
            return new Fetched((int)response.StatusCode, response.Content.Headers.ContentType?.MediaType, body, bytes.Length);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            say($"  -> no answer: {ex.GetType().Name}");
            await File.WriteAllTextAsync(Path.Combine(folder, fileName), "", new UTF8Encoding(false));
            return new Fetched(0, null, "", 0);
        }
    }

    // ---- Analysis: each line answers an item of LS 5.5 marked (confirm) ----

    private static void AnalyzeProperty(Fetched page, IReadOnlyList<string> requestedFields, int pageSize, string form, Action<string> say)
    {
        say($"  Request form: {form}. $top={pageSize} (replication role evidence, LS Q2a: a key without the role is limited to 25).");
        if (!TryParse(page, out var root, say)) { say(""); return; }
        using (root)
        {
            var records = Records(root.RootElement);
            say($"  Property records on this page: {records.Count} (asked for up to {pageSize}).");
            ReportNextLink(root.RootElement, say);
            if (records.Count == 0) { say(""); return; }

            var first = records[0];
            var names = first.EnumerateObject().Select(p => p.Name).ToList();
            say($"  Fields on the first record ({names.Count}): {string.Join(", ", names)}");
            var absent = requestedFields.Where(f => !names.Contains(f)).ToList();
            say($"  Requested but absent from the first record: {(absent.Count == 0 ? "none" : string.Join(", ", absent))} (a field a record leaves out may simply be empty for it)");
            var extra = names.Where(n => !requestedFields.Contains(n) && n != "Media").ToList();
            say($"  Returned but not requested: {(extra.Count == 0 ? "none" : string.Join(", ", extra))}");

            // Masked values: a string made only of asterisks.
            var masked = records.SelectMany(r => r.EnumerateObject()).Where(p => p.Value.ValueKind == JsonValueKind.String && IsMasked(p.Value.GetString())).Select(p => p.Name).Distinct().Order().ToList();
            say($"  Masked values (strings of only asterisks) seen in fields: {(masked.Count == 0 ? "none on this page" : string.Join(", ", masked))}");
            var maskedExamples = records.SelectMany(r => r.EnumerateObject()).Where(p => p.Value.ValueKind == JsonValueKind.String && IsMasked(p.Value.GetString())).Select(p => p.Value.GetString()!).Distinct().Take(3);
            say($"  Masked form examples: {string.Join(" | ", maskedExamples.DefaultIfEmpty("none"))}");

            // Office and agent names on Property itself.
            foreach (var field in new[] { "ListOfficeName", "ListAgentFullName", "ListOfficePhone", "ListOfficeMlsId" })
            {
                var present = records.Count(r => r.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) && !IsMasked(v.GetString()));
                say($"  {field}: non-empty on {present} of {records.Count} records");
            }
            var statusCounts = records.Where(r => r.TryGetProperty("StandardStatus", out _)).GroupBy(r => r.GetProperty("StandardStatus").ToString()).Select(g => $"{g.Key} {g.Count()}");
            say($"  StandardStatus values on the page: {string.Join(", ", statusCounts.DefaultIfEmpty("none"))}");
            foreach (var field in new[] { "InternetEntireListingDisplayYN", "InternetAddressDisplayYN" })
            {
                var values = records.Where(r => r.TryGetProperty(field, out _)).GroupBy(r => r.GetProperty(field).ToString()).Select(g => $"{g.Key} {g.Count()}");
                say($"  {field} values: {string.Join(", ", values.DefaultIfEmpty("field absent"))}");
            }

            // Media expansion.
            var withMedia = records.Where(r => r.TryGetProperty("Media", out var m) && m.ValueKind == JsonValueKind.Array).ToList();
            say($"  Media expanded on {withMedia.Count} of {records.Count} records.");
            var media = withMedia.SelectMany(r => r.GetProperty("Media").EnumerateArray()).Where(m => m.ValueKind == JsonValueKind.Object).ToList();
            if (media.Count > 0)
            {
                var mediaNames = media.SelectMany(m => m.EnumerateObject().Select(p => p.Name)).Distinct().Order().ToList();
                say($"  Media fields seen ({media.Count} items): {string.Join(", ", mediaNames)}");
                var urlFields = mediaNames.Where(n => n.Contains("url", StringComparison.OrdinalIgnoreCase) || n.Contains("uri", StringComparison.OrdinalIgnoreCase)).ToList();
                say($"  URL-like media fields (resized variants would show here): {string.Join(", ", urlFields.DefaultIfEmpty("none"))}");
                var hosts = media.SelectMany(m => m.EnumerateObject()).Where(p => urlFields.Contains(p.Name) && p.Value.ValueKind == JsonValueKind.String)
                    .Select(p => Uri.TryCreate(p.Value.GetString(), UriKind.Absolute, out var u) ? u.Scheme + "://" + u.Host : "(not an absolute URL)").Distinct().Order().ToList();
                say($"  Photo hosts (for MediaHosts and the CSP): {string.Join(", ", hosts.DefaultIfEmpty("none"))}");
                var sizes = media.Where(m => m.TryGetProperty("ImageWidth", out _)).Take(3).Select(m => $"{m.GetProperty("ImageWidth")}x{(m.TryGetProperty("ImageHeight", out var h) ? h.ToString() : "?")}");
                say($"  First image sizes: {string.Join(", ", sizes.DefaultIfEmpty("none"))}");
                say($"  Media per listing: min {withMedia.Min(r => r.GetProperty("Media").GetArrayLength())}, max {withMedia.Max(r => r.GetProperty("Media").GetArrayLength())}");
            }
        }
        say("");
    }

    private static void AnalyzeKeys(Fetched page, int pageSize, Action<string> say)
    {
        say($"  Request form: $top={pageSize} (replication role evidence, LS Q2a: ordinary keys are limited to 25).");
        if (!TryParse(page, out var root, say)) { say(""); return; }
        using (root)
        {
            var records = Records(root.RootElement);
            say($"  Key records on this page: {records.Count} (asked for up to {pageSize}).");
            ReportNextLink(root.RootElement, say);
            var fields = records.SelectMany(r => r.EnumerateObject().Select(p => p.Name)).Distinct().Order().ToList();
            say($"  Fields on key records: {string.Join(", ", fields.DefaultIfEmpty("none"))}");
        }
        say("");
    }

    private static void AnalyzeOpenHouse(Fetched page, Action<string> say)
    {
        if (!TryParse(page, out var root, say)) { say(""); return; }
        using (root)
        {
            var records = Records(root.RootElement);
            say($"  OpenHouse records on this page: {records.Count}.");
            ReportNextLink(root.RootElement, say);
            if (records.Count > 0)
            {
                var names = records.SelectMany(r => r.EnumerateObject().Select(p => p.Name)).Distinct().Order().ToList();
                say($"  OpenHouse field names: {string.Join(", ", names)}");
                foreach (var record in records.Take(3))
                {
                    var times = new[] { "OpenHouseDate", "OpenHouseStartTime", "OpenHouseEndTime" }.Select(n => record.TryGetProperty(n, out var v) ? $"{n}={v}" : $"{n}=(absent)");
                    say($"  Times (a trailing Z or offset means UTC or offset-aware; none means local time, converted from America/Chicago): {string.Join("; ", times)}");
                }
                var unknownListings = records.Count(r => !r.TryGetProperty("ListingKey", out var k) || k.ValueKind != JsonValueKind.String);
                say($"  Records without a ListingKey: {unknownListings}");
            }
        }
        say("");
    }

    private static void ReportNextLink(JsonElement root, Action<string> say)
    {
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("@odata.nextLink", out var link) && link.ValueKind == JsonValueKind.String)
        {
            var text = link.GetString() ?? "";
            if (Uri.TryCreate(text, UriKind.Absolute, out var absolute))
            {
                var names = absolute.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(q => Uri.UnescapeDataString(q.Split('=')[0]));
                say($"  @odata.nextLink: present, absolute URL on {absolute.Host}{absolute.AbsolutePath}, query parameters: {string.Join(", ", names)}");
            }
            else say($"  @odata.nextLink: present, not an absolute URL (relative form), {text.Length} characters, starts with '{text[..Math.Min(40, text.Length)]}'");
        }
        else
        {
            var others = root.ValueKind == JsonValueKind.Object ? root.EnumerateObject().Select(p => p.Name).Where(n => n.StartsWith('@') || n.StartsWith("odata", StringComparison.OrdinalIgnoreCase)).ToList() : [];
            say($"  @odata.nextLink: absent. Other top-level annotations: {string.Join(", ", others.DefaultIfEmpty("none"))}");
        }
    }

    // ---- Helpers ----

    private static bool TryParse(Fetched page, out JsonDocument document, Action<string> say)
    {
        document = null!;
        if (page.Status is < 200 or >= 300) { say("  (no JSON analysis: the request did not succeed)"); return false; }
        try { document = JsonDocument.Parse(page.Body); return true; }
        catch (JsonException) { say("  (the body is not JSON; see the saved file)"); return false; }
    }

    private static List<JsonElement> Records(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.Object).ToList() : [];

    /// <summary>A string made only of asterisks is how a feed hides a value the key may not see (LS 5.5, confirm).</summary>
    public static bool IsMasked(string? value) => ResoVendorProfile.Spark.IsMasked(value);

    /// <summary>The property names of a <c>$metadata</c> entity type, or null when the document or the entity is missing.</summary>
    public static HashSet<string>? EntityProperties(string xml, string entity)
    {
        if (string.IsNullOrWhiteSpace(xml)) return null;
        try
        {
            var type = XDocument.Parse(xml).Descendants().FirstOrDefault(e => e.Name.LocalName == "EntityType" && (string?)e.Attribute("Name") == entity);
            return type is null ? null : type.Elements().Where(e => e.Name.LocalName == "Property").Select(e => (string?)e.Attribute("Name")).Where(n => n is not null).Select(n => n!).ToHashSet(StringComparer.Ordinal);
        }
        catch (System.Xml.XmlException) { return null; }
    }

    /// <summary>Replaces the token wherever it appears. The probe never has a reason to write it, so this is a last line of defense.</summary>
    public static string Redact(string text, string token) => token.Length == 0 ? text : text.Replace(token, "[token]", StringComparison.Ordinal);

    private static string? FindRepoRoot()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "RealEstateMLS.slnx"))) return dir.FullName;
        return null;
    }

    private static bool IgnoresLocal(string root)
    {
        var file = Path.Combine(root, ".gitignore");
        return File.Exists(file) && File.ReadAllLines(file).Any(l => l.Trim() == ".local/");
    }

    private sealed record ProbeOptions(IReadOnlyList<string> Statuses, int? SinceHours, int? SoldMonths)
    {
        public static ProbeOptions Parse(string[] args)
        {
            var statuses = new List<string> { "Active", "Pending" };
            int? since = null, sold = null;
            for (var i = 1; i < args.Length - 1; i++)
            {
                if (args[i] == "--statuses") statuses = args[i + 1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                else if (args[i] == "--since-hours" && int.TryParse(args[i + 1], out var h) && h > 0) since = h;
                else if (args[i] == "--sold-months" && int.TryParse(args[i + 1], out var m) && m > 0) sold = m;
            }
            return new ProbeOptions(statuses, since, sold);
        }
    }
}
