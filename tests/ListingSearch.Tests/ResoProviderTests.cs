using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using ListingSearch.Web.Data;
using ListingSearch.Web.Listings;
using ListingSearch.Web.Listings.Reso;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace ListingSearch.Tests;

internal sealed class HandlerClients(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
}

internal sealed class CapturingLogger<T> : ILogger<T>
{
    public List<string> Lines { get; } = [];
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Lines.Add(formatter(state, exception) + " " + exception);
}

/// <summary>The RESO provider against hand-written fixtures and a fake handler. No test here can reach the network.</summary>
public class ResoProviderTests
{
    /// <summary>A recognisable fake token. Not a credential.</summary>
    internal const string FakeToken = "FAKE-TOKEN-0000-NOT-A-REAL-ONE-123456789";

    private readonly FakeFeedHandler _handler = new();
    private readonly List<TimeSpan> _delays = [];
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 7, 10, 15, 0, 0, TimeSpan.Zero));
    private readonly CapturingLogger<ResoWebApiProvider> _log = new();

    internal static IConfiguration Config(Dictionary<string, string?>? extra = null)
    {
        var values = new Dictionary<string, string?> { ["Sources:roam:Vendor"] = "Spark", ["Sources:roam:AccessToken"] = FakeToken };
        foreach (var (k, v) in extra ?? []) values[k] = v;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private ResoWebApiProvider Provider(Dictionary<string, string?>? extra = null) =>
        new(new HandlerClients(_handler), Config(extra), _time, _log, (span, _) => { _delays.Add(span); return Task.CompletedTask; });

    internal static ListingSourceInfo Source(int requestsToday = 0, int? soldMonths = null, params string[] statuses) =>
        new(1, "roam", "ROAM MLS", ListingProviderKind.ResoWebApi, MediaMode.RemoteUrl, statuses.Length == 0 ? ["Active", "Pending"] : statuses, false, soldMonths, requestsToday);

    private static async Task<List<T>> All<T>(IAsyncEnumerable<T> stream) { var list = new List<T>(); await foreach (var x in stream) list.Add(x); return list; }

    private static readonly DateTime To = new(2026, 7, 10, 15, 0, 0, DateTimeKind.Utc);

    // ---- Paging, windows, select ----

    [Fact]
    public async Task It_pages_by_the_next_link_until_it_is_exhausted()
    {
        var batches = await All(Provider().FetchChangedAsync(Source(), null, To, default));
        Assert.Equal(2, batches.Count);
        Assert.Equal([3 - 1, 2], batches.Select(b => b.Listings.Count).ToList());   // one record of page 1 is skipped
        Assert.Equal(2, _handler.Requests.Count);
        Assert.Contains("$skiptoken=EXAMPLE-PAGE-2", _handler.Requests[1].Url.Replace("%24", "$"));
        Assert.All(batches, b => Assert.Equal(1, b.Requests));
    }

    [Fact]
    public async Task An_incremental_request_names_both_ends_and_there_is_no_orderby()
    {
        await All(Provider().FetchChangedAsync(Source(), To.AddHours(-1), To, default));
        var first = _handler.Requests[0].Query;
        Assert.Contains("ModificationTimestamp ge 2026-07-10T14:00:00Z and ModificationTimestamp le 2026-07-10T15:00:00Z", first);
        var parameters = first.TrimStart('?').Split('&').Select(p => p.Split('=')[0]).ToList();
        Assert.DoesNotContain("$orderby", parameters);
        Assert.Contains("(StandardStatus eq 'Active' or StandardStatus eq 'Pending')", first);
        Assert.Contains("$top=200", first);
    }

    [Fact]
    public async Task The_select_list_equals_the_constant_and_holds_no_forbidden_field()
    {
        await All(Provider().FetchChangedAsync(Source(), null, To, default));
        var select = _handler.Requests[0].Query.TrimStart('?').Split('&').Single(p => p.StartsWith("$select=", StringComparison.Ordinal))["$select=".Length..];
        Assert.Equal(ResoRequests.Select(ResoRequests.PropertyFields), select);
        foreach (var field in select.Split(','))
            foreach (var fragment in ResoRequests.ForbiddenFragments)
                Assert.DoesNotContain(fragment, field, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Sold_listings_are_requested_only_within_the_sold_window()
    {
        await All(Provider().FetchChangedAsync(Source(0, 6, "Active", "Closed"), null, To, default));
        Assert.Contains("(StandardStatus eq 'Closed' and CloseDate ge 2026-01-10)", _handler.Requests[0].Query);
    }

    [Fact]
    public async Task The_request_carries_the_bearer_token_json_accept_and_the_user_agent()
    {
        await All(Provider().FetchChangedAsync(Source(), null, To, default));
        Assert.All(_handler.Requests, r => Assert.Equal(("Bearer", ResoProviderTests.FakeToken, "application/json"), (r.AuthorizationScheme, r.AuthorizationParameter, r.Accept)));
    }

    // ---- Lease frequency field (L10-R) ----

    private const string LeaseField = "Lease_sp_Details_co_Lease_sp_Amount_sp_Frequency";

    private string SelectOfFirstRequest() =>
        _handler.Requests[0].Query.TrimStart('?').Split('&').Single(p => p.StartsWith("$select=", StringComparison.Ordinal))["$select=".Length..];

    [Fact]
    public async Task A_configured_lease_field_ends_the_select_list_and_a_blank_one_leaves_it_out()
    {
        await All(Provider(new() { ["Sources:roam:LeaseFrequencyField"] = LeaseField }).FetchChangedAsync(Source(), null, To, default));
        Assert.Equal(ResoRequests.Select([.. ResoRequests.PropertyFields, LeaseField]), SelectOfFirstRequest());

        _handler.Requests.Clear();
        await All(Provider(new() { ["Sources:roam:LeaseFrequencyField"] = "  " }).FetchChangedAsync(Source(), null, To, default));
        Assert.Equal(ResoRequests.Select(ResoRequests.PropertyFields), SelectOfFirstRequest());
    }

    [Theory]
    [InlineData("Bad Field")]
    [InlineData("Field,Other")]
    [InlineData("A;B")]
    [InlineData("ShowingInstructions")]
    [InlineData("Custom_PrivateRemarks_x")]
    public async Task A_lease_field_that_is_not_a_plain_field_name_is_refused_before_any_request(string name)
    {
        var ex = await Assert.ThrowsAsync<FeedConfigurationException>(() => All(Provider(new() { ["Sources:roam:LeaseFrequencyField"] = name }).FetchChangedAsync(Source(), null, To, default)));
        Assert.Equal("Sources:roam:LeaseFrequencyField is not a field name.", ex.Message);
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task The_lease_frequency_is_read_from_the_named_field_only()
    {
        var withField = await All(Provider(new() { ["Sources:roam:LeaseFrequencyField"] = LeaseField }).FetchChangedAsync(Source(), null, To, default));
        Assert.Equal("Monthly", withField[0].Listings.Single(x => x.ListingId == "EX100001").LeaseAmountFrequency);
        Assert.Equal("Annually", withField[0].Listings.Single(x => x.ListingId == "EX100002").LeaseAmountFrequency);
        Assert.DoesNotContain("Monthly", withField[0].Listings.Single(x => x.ListingId == "EX100001").Details);   // never leaks into the details bag

        var without = await All(Provider().FetchChangedAsync(Source(), null, To, default));
        Assert.All(without.SelectMany(b => b.Listings), l => Assert.Null(l.LeaseAmountFrequency));
    }

    // ---- Mapping ----

    [Fact]
    public async Task A_listing_maps_one_to_one_with_media_and_the_status_kept_in_details()
    {
        var batches = await All(Provider().FetchChangedAsync(Source(), null, To, default));
        var l = batches[0].Listings.Single(x => x.ListingId == "EX100001");
        Assert.Equal(("EXKEY0000000000001", "Active", 245000m, 259000m, "412"), (l.ListingKey, l.StandardStatus, l.ListPrice, l.OriginalListPrice, l.StreetNumber));
        Assert.Equal(new DateTime(2026, 12, 8, 15, 4, 5, DateTimeKind.Utc), l.ModificationTimestamp);
        Assert.Equal((3, 2.5m, 1850, 0.25m, 1998, 2), (l.BedroomsTotal, l.BathroomsTotalDecimal, l.LivingArea, l.LotSizeAcres, l.YearBuilt, l.GarageSpaces));
        Assert.True(l.PoolPrivateYN);
        Assert.Equal(("Example Bayou Realty", "Alex Example"), (l.ListOfficeName, l.ListAgentFullName));
        Assert.Equal("{\"MlsStatus\":\"Active\"}", l.Details);
        Assert.Equal(["https://photos.example.com/ex100001/1.jpg", "https://photos.example.com/ex100001/2.jpg", "https://photos.example.com/ex100001/3.jpg"], l.Media.Select(m => m.Url).ToList());
        Assert.Equal(("Front of house", 1024, 768), (l.Media[0].Caption, l.Media[0].Width, l.Media[0].Height));
        Assert.Null(l.Media[1].Caption);
    }

    [Fact]
    public async Task Masked_values_become_null_and_a_masked_price_skips_and_counts_the_listing()
    {
        var batches = await All(Provider().FetchChangedAsync(Source(), null, To, default));
        var land = batches[0].Listings.Single(x => x.ListingId == "EX100002");
        Assert.Null(land.ListAgentFullName);
        Assert.Equal("Example Bayou Realty", land.ListOfficeName);
        Assert.DoesNotContain(batches.SelectMany(b => b.Listings), x => x.ListingId == "EX100003");
        Assert.Equal([1, 0], batches.Select(b => b.Skipped).ToList());
    }

    [Fact]
    public async Task Missing_values_flags_and_closed_listings_map_as_documented()
    {
        var batches = await All(Provider().FetchChangedAsync(Source(), null, To, default));
        var closed = batches[1].Listings.Single(x => x.ListingId == "EX100004");
        Assert.Equal((147500m, new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc), false, true), (closed.ClosePrice, closed.CloseDate, closed.InternetAddressDisplayYN, closed.InternetEntireListingDisplayYN));
        var pending = batches[1].Listings.Single(x => x.ListingId == "EX100005");
        Assert.Null(pending.ListOfficeName);
        Assert.Single(pending.Media);
    }

    [Theory]
    [InlineData("{\"ListingKey\":\"K\",\"ListingId\":\"1\",\"StandardStatus\":\"Active\",\"ListPrice\":1,\"ModificationTimestamp\":\"2026-01-01T00:00:00Z\",\"InternetAddressDisplayYN\":\"****\"}", false)]
    [InlineData("{\"ListingKey\":\"K\",\"ListingId\":\"1\",\"StandardStatus\":\"Active\",\"ListPrice\":1,\"ModificationTimestamp\":\"2026-01-01T00:00:00Z\"}", true)]
    [InlineData("{\"ListingKey\":\"K\",\"ListingId\":\"1\",\"StandardStatus\":\"Active\",\"ListPrice\":1,\"ModificationTimestamp\":\"2026-01-01T00:00:00Z\",\"InternetAddressDisplayYN\":false}", false)]
    public void A_masked_or_unreadable_display_flag_fails_closed_and_an_absent_one_means_displayable(string json, bool address)
    {
        using var doc = JsonDocument.Parse(json);
        var record = ResoListingMapper.MapListing(ResoVendorProfile.Spark, doc.RootElement).Record!;
        Assert.Equal(address, record.InternetAddressDisplayYN);
    }

    [Theory]
    [InlineData("{\"ListingId\":\"1\",\"StandardStatus\":\"Active\",\"ListPrice\":1,\"ModificationTimestamp\":\"2026-01-01T00:00:00Z\"}", ResoListingMapper.SkipReason.MissingKey)]
    [InlineData("{\"ListingKey\":\"K\",\"ListingId\":\"***\",\"StandardStatus\":\"Active\",\"ListPrice\":1,\"ModificationTimestamp\":\"2026-01-01T00:00:00Z\"}", ResoListingMapper.SkipReason.MissingMlsNumber)]
    [InlineData("{\"ListingKey\":\"K\",\"ListingId\":\"1\",\"StandardStatus\":\"**\",\"ListPrice\":1,\"ModificationTimestamp\":\"2026-01-01T00:00:00Z\"}", ResoListingMapper.SkipReason.MissingStatus)]
    [InlineData("{\"ListingKey\":\"K\",\"ListingId\":\"1\",\"StandardStatus\":\"Active\",\"ModificationTimestamp\":\"2026-01-01T00:00:00Z\"}", ResoListingMapper.SkipReason.MissingPrice)]
    [InlineData("{\"ListingKey\":\"K\",\"ListingId\":\"1\",\"StandardStatus\":\"Active\",\"ListPrice\":1}", ResoListingMapper.SkipReason.MissingModified)]
    public void A_record_missing_a_required_value_is_skipped_with_the_reason(string json, ResoListingMapper.SkipReason reason)
    {
        using var doc = JsonDocument.Parse(json);
        var result = ResoListingMapper.MapListing(ResoVendorProfile.Spark, doc.RootElement);
        Assert.Null(result.Record);
        Assert.Equal(reason, result.Skipped);
    }

    [Fact]
    public void Long_text_is_cut_to_the_column_length_and_non_https_photo_urls_are_dropped()
    {
        var json = "{\"ListingKey\":\"K\",\"ListingId\":\"1\",\"StandardStatus\":\"Active\",\"ListPrice\":\"$5\",\"ModificationTimestamp\":\"2026-01-01T00:00:00Z\",\"City\":\"" + new string('x', 300)
            + "\",\"Media\":[{\"MediaURL\":\"http://photos.example.com/a.jpg\"},{\"MediaURL\":\"https://photos.example.com/b.jpg\",\"Order\":5}]}";
        using var doc = JsonDocument.Parse(json);
        var record = ResoListingMapper.MapListing(ResoVendorProfile.Spark, doc.RootElement).Record;
        Assert.Null(record);   // "$5" is not a number
        json = json.Replace("\"$5\"", "5");
        using var doc2 = JsonDocument.Parse(json);
        record = ResoListingMapper.MapListing(ResoVendorProfile.Spark, doc2.RootElement).Record!;
        Assert.Equal(100, record.City!.Length);
        Assert.Equal(["https://photos.example.com/b.jpg"], record.Media.Select(m => m.Url).ToList());
    }

    // ---- Open houses and keys ----

    [Fact]
    public async Task Open_houses_map_exact_and_local_times_to_UTC()
    {
        var rows = await All(Provider().FetchUpcomingOpenHousesAsync(Source(), default));
        Assert.Contains("$filter=OpenHouseStartTime ge 2026-07-10T00:00:00Z", _handler.Requests[0].Query);
        Assert.Contains("$select=OpenHouseKey,ListingKey,OpenHouseStartTime,OpenHouseEndTime,OpenHouseRemarks", _handler.Requests[0].Query);
        Assert.Equal(["EXOH0000001", "EXOH0000002", "EXOH0000003"], rows.Select(r => r.OpenHouseKey).ToList());
        Assert.Equal(new DateTime(2026, 12, 12, 17, 0, 0, DateTimeKind.Utc), rows[0].StartUtc);   // 11:00 at -06:00
        Assert.Equal(new DateTime(2026, 7, 18, 19, 0, 0, DateTimeKind.Utc), rows[1].StartUtc);    // 14:00 local, Central daylight time
        Assert.Equal(new DateTime(2026, 7, 18, 21, 0, 0, DateTimeKind.Utc), rows[1].EndUtc);
        Assert.Null(rows[1].Remarks);
    }

    [Fact]
    public async Task Open_houses_that_have_ended_are_not_returned()
    {
        _time.Set(new DateTimeOffset(2026, 12, 12, 19, 30, 0, TimeSpan.Zero));   // after the first one ended (19:00Z)
        var rows = await All(Provider().FetchUpcomingOpenHousesAsync(Source(), default));
        Assert.Equal(["EXOH0000003"], rows.Select(r => r.OpenHouseKey).ToList());
    }

    [Fact]
    public async Task The_key_stream_follows_next_links_with_the_large_page_size()
    {
        var keys = await All(Provider().FetchCurrentKeysAsync(Source(), default));
        Assert.Equal(["EXKEY0000000000001", "EXKEY0000000000002", "EXKEY0000000000003", "EXKEY0000000000004", "EXKEY0000000000005"], keys);
        Assert.Contains("$select=ListingKey&$top=1000", _handler.Requests[0].Query);
        Assert.Equal(2, _handler.Requests.Count);
    }

    // ---- Budget, spacing, retries ----

    [Fact]
    public async Task A_429_with_Retry_After_is_waited_out_then_retried()
    {
        _handler.Override = (_, n) => n == 1 ? new HttpResponseMessage((HttpStatusCode)429) { Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(7)) } } : null;
        var batches = await All(Provider().FetchChangedAsync(Source(), null, To, default));
        Assert.Equal(2, batches[0].Requests);   // the retry counts
        Assert.Contains(TimeSpan.FromSeconds(7), _delays);
        Assert.Equal(3, _handler.Requests.Count);
    }

    [Fact]
    public async Task Server_errors_back_off_and_after_three_retries_the_pass_fails_without_the_token_in_the_message()
    {
        _handler.Override = (_, _) => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        var provider = Provider();
        var ex = await Assert.ThrowsAsync<FeedException>(() => All(provider.FetchChangedAsync(Source(), null, To, default)));
        Assert.Equal(4, _handler.Requests.Count);
        foreach (var s in new[] { 2, 4, 8 }) Assert.Contains(TimeSpan.FromSeconds(s), _delays);   // the fake clock does not advance, so pacing waits also appear
        Assert.Contains("HTTP 503", ex.Message);
        Assert.DoesNotContain(FakeToken, ex.Message);
        Assert.Equal(4, provider.TakeRequests("roam"));
        Assert.Equal(0, provider.TakeRequests("roam"));
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(400)]
    public async Task A_rejection_is_not_retried(int status)
    {
        _handler.Override = (_, _) => new HttpResponseMessage((HttpStatusCode)status);
        var ex = await Assert.ThrowsAsync<FeedException>(() => All(Provider().FetchChangedAsync(Source(), null, To, default)));
        Assert.Single(_handler.Requests);
        Assert.Contains($"HTTP {status}", ex.Message);
    }

    [Fact]
    public async Task Requests_are_spaced_to_stay_under_the_five_minute_budget()
    {
        await All(Provider().FetchChangedAsync(Source(), null, To, default));
        Assert.Contains(TimeSpan.FromMilliseconds(500), _delays);   // 600 per five minutes
    }

    [Fact]
    public async Task The_daily_cap_stops_a_pass_cleanly_with_a_reason_that_resumes_tomorrow()
    {
        var provider = Provider(new() { ["Sources:roam:MaxRequestsPerDay"] = "5" });
        var ex = await Assert.ThrowsAsync<FeedRequestCapException>(() => All(provider.FetchChangedAsync(Source(requestsToday: 4), null, To, default)));
        Assert.Single(_handler.Requests);   // one request fit under the cap, the second page did not
        Assert.Contains("daily request cap of 5", ex.Message);
        Assert.Contains("midnight UTC", ex.Message);
        Assert.Equal(1, provider.TakeRequests("roam"));
    }

    // ---- Configuration and where the token may go ----

    [Fact]
    public async Task A_missing_token_or_vendor_or_a_foreign_base_url_is_refused_naming_the_key_only()
    {
        foreach (var (key, value, expected) in new[]
        {
            ("Sources:roam:AccessToken", "", "Sources:roam:AccessToken is not set"),
            ("Sources:roam:Vendor", "Acme", "Sources:roam:Vendor is not a vendor"),
            ("Sources:roam:BaseUrl", "https://example.com/odata/", "Sources:roam:BaseUrl must be an https address on sparkapi.com")
        })
        {
            var ex = await Assert.ThrowsAsync<FeedConfigurationException>(() => All(Provider(new() { [key] = value }).FetchCurrentKeysAsync(Source(), default)));
            Assert.Contains(expected, ex.Message);
            Assert.DoesNotContain("example.com", ex.Message);
        }
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task A_next_link_that_leaves_the_vendors_host_is_never_followed()
    {
        _handler.Override = (_, n) => n == 1 ? FakeFeedHandler.Json("{\"value\":[],\"@odata.nextLink\":\"https://evil.example.com/steal\"}") : null;
        var ex = await Assert.ThrowsAsync<FeedException>(() => All(Provider().FetchChangedAsync(Source(), null, To, default)));
        Assert.Single(_handler.Requests);
        Assert.Contains("outside the vendor's host", ex.Message);
    }

    [Fact]
    public async Task A_relative_next_link_is_resolved_against_the_base()
    {
        _handler.Override = (_, n) => n == 1 ? FakeFeedHandler.Json("{\"value\":[],\"@odata.nextLink\":\"Property?$skiptoken=EXAMPLE-PAGE-2\"}") : null;
        var batches = await All(Provider().FetchChangedAsync(Source(), null, To, default));
        Assert.Equal(2, batches.Count);
        Assert.Equal("/Version/3/Reso/OData/Property", _handler.Requests[1].Path);
    }

    [Fact]
    public async Task The_token_is_in_no_log_line_and_no_exception_text()
    {
        _handler.Override = (_, _) => new HttpResponseMessage(HttpStatusCode.BadGateway);
        var provider = Provider();
        var ex = await Assert.ThrowsAsync<FeedException>(() => All(provider.FetchChangedAsync(Source(), null, To, default)));
        Assert.DoesNotContain(FakeToken, ex.ToString());
        Assert.NotEmpty(_log.Lines);
        Assert.All(_log.Lines, line => Assert.DoesNotContain(FakeToken, line));
    }

    // ---- Fixtures hold no credentials ----

    [Fact]
    public void No_fixture_contains_a_bearer_token_an_access_token_or_an_authorization_header()
    {
        var files = Directory.GetFiles(FakeFeedHandler.FixtureFolder);
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            foreach (var bad in new[] { "Bearer ", "access_token", "Authorization" })
                Assert.False(text.Contains(bad, StringComparison.OrdinalIgnoreCase), $"{Path.GetFileName(file)} contains {bad}");
        }
    }

    // ---- Listing area (L10-A) ----

    [Fact]
    public void CountyFilter_names_one_or_four_parishes_doubles_an_apostrophe_and_is_null_for_none()
    {
        Assert.Equal("(CountyOrParish eq 'Terrebonne')", ResoRequests.CountyFilter(["Terrebonne"]));
        Assert.Equal("(CountyOrParish eq 'Assumption' or CountyOrParish eq 'Lafourche' or CountyOrParish eq 'St. Mary' or CountyOrParish eq 'Terrebonne')",
            ResoRequests.CountyFilter(["Assumption", "Lafourche", "St. Mary", "Terrebonne"]));
        Assert.Equal("(CountyOrParish eq 'O''Brien')", ResoRequests.CountyFilter(["O'Brien"]));
        Assert.Equal("(CountyOrParish eq 'Bad  or 1 eq 1')", ResoRequests.CountyFilter(["Bad ) or (1 eq 1"]));
        Assert.Null(ResoRequests.CountyFilter([]));
        Assert.Null(ResoRequests.CountyFilter(null));
        Assert.Null(ResoRequests.CountyFilter([" ", ";"]));
    }

    [Fact]
    public void And_joins_only_the_filters_that_exist()
    {
        Assert.Equal("a and b", ResoRequests.And("a", null, "b"));
        Assert.Null(ResoRequests.And(null, " "));
    }

    [Fact]
    public async Task With_an_area_both_requests_carry_the_parish_clause_and_without_one_neither_does()
    {
        const string clause = "and (CountyOrParish eq 'Lafourche' or CountyOrParish eq 'St. Mary')";
        var area = Source() with { CountiesOrParishes = ["Lafourche", "St. Mary"] };
        await All(Provider().FetchChangedAsync(area, null, To, default));
        Assert.Contains(clause, _handler.Requests[0].Query);   // later pages follow the feed's own next link
        _handler.Requests.Clear();
        await All(Provider().FetchCurrentKeysAsync(area, default));
        Assert.Contains("$select=ListingKey", _handler.Requests[0].Query);
        Assert.Contains(clause, _handler.Requests[0].Query);

        _handler.Requests.Clear();
        await All(Provider().FetchChangedAsync(Source(), null, To, default));
        Assert.DoesNotContain("CountyOrParish eq", _handler.Requests[0].Query);
        _handler.Requests.Clear();
        await All(Provider().FetchCurrentKeysAsync(Source(), default));
        Assert.DoesNotContain("CountyOrParish eq", _handler.Requests[0].Query);
    }

    [Fact]
    public async Task When_the_vendor_cannot_filter_by_county_no_clause_is_sent_and_the_guard_counts_the_records_it_drops()
    {
        var area = Source() with { CountiesOrParishes = ["Lafourche"] };
        var batches = await All(Provider(new() { ["Sources:roam:FiltersByCounty"] = "false" }).FetchChangedAsync(area, null, To, default));
        Assert.All(_handler.Requests, r => Assert.DoesNotContain("CountyOrParish eq", r.Query));
        Assert.Equal(["EX100004"], batches.SelectMany(b => b.Listings).Select(l => l.ListingId).ToList());
        Assert.Equal(3, batches.Sum(b => b.OutOfArea));   // three mapped Terrebonne records are outside a Lafourche-only area
    }
}
