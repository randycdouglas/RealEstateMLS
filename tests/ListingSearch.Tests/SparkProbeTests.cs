using System.Net;
using ListingSearch.Web.Listings.Reso;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace ListingSearch.Tests;

public class SparkProbeTests : IDisposable
{
    /// <summary>A recognisable fake token, 40 characters. Not a credential.</summary>
    private const string FakeToken = "FAKE-TOKEN-0000-NOT-A-REAL-ONE-123456789";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ls-probe-" + Guid.NewGuid().ToString("N"));
    private readonly StringWriter _console = new();
    private readonly FakeFeedHandler _handler = new();

    public SparkProbeTests()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, ".gitignore"), "bin/\n.local/\n");
    }

    public void Dispose() => Directory.Delete(_root, true);

    private static IConfiguration Config(string? token = FakeToken, string? baseUrl = null)
    {
        var values = new Dictionary<string, string?>();
        if (token is not null) values[SparkProbe.TokenKey] = token;
        if (baseUrl is not null) values[SparkProbe.BaseUrlKey] = baseUrl;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "test";
        public string ContentRootPath { get; set; } = "";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    private Task<int> Run(IConfiguration config, string environment = "Development", params string[] extra) =>
        SparkProbe.RunAsync(config, new Env(environment), ["probe-spark", .. extra], _console, _handler, _root, new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 15, 0, 0, TimeSpan.Zero)));

    private IEnumerable<string> OutputFiles() => Directory.Exists(Path.Combine(_root, ".local")) ? Directory.EnumerateFiles(Path.Combine(_root, ".local"), "*", SearchOption.AllDirectories) : [];

    // ---- It refuses to run ----

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("too-short")]
    public async Task It_refuses_without_a_usable_token_and_touches_nothing(string? token)
    {
        var code = await Run(Config(token));
        Assert.Equal(2, code);
        Assert.Empty(_handler.Requests);
        Assert.Empty(OutputFiles());
        Assert.Contains("Nothing was requested", _console.ToString());
    }

    [Fact]
    public async Task The_message_without_a_token_tells_the_owner_what_to_run()
    {
        await Run(Config(null));
        Assert.Contains("save-spark-token.ps1", _console.ToString());
        Assert.Contains("run-spark-probe.ps1", _console.ToString());
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task It_refuses_outside_Development(string environment)
    {
        Assert.Equal(2, await Run(Config(), environment));
        Assert.Empty(_handler.Requests);
        Assert.Empty(OutputFiles());
    }

    [Theory]
    [InlineData("http://replication.sparkapi.com/Version/3/Reso/OData/")]
    [InlineData("https://example.com/Version/3/Reso/OData/")]
    [InlineData("https://sparkapi.com.evil.example/")]
    [InlineData("not a url")]
    public async Task It_never_sends_the_token_to_a_host_outside_the_vendors(string baseUrl)
    {
        Assert.Equal(2, await Run(Config(baseUrl: baseUrl)));
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task It_refuses_when_the_output_folder_is_not_git_ignored()
    {
        File.WriteAllText(Path.Combine(_root, ".gitignore"), "bin/\n");
        Assert.Equal(2, await Run(Config()));
        Assert.Empty(_handler.Requests);
    }

    // ---- What it does ----

    [Fact]
    public async Task It_makes_exactly_four_read_only_requests_with_the_bearer_token()
    {
        Assert.Equal(0, await Run(Config()));
        Assert.Equal(["/Version/3/Reso/OData/$metadata", "/Version/3/Reso/OData/Property", "/Version/3/Reso/OData/Property", "/Version/3/Reso/OData/OpenHouse"], _handler.Requests.Select(r => r.Path).ToList());
        Assert.All(_handler.Requests, r => Assert.Equal(("Bearer", FakeToken), (r.AuthorizationScheme, r.AuthorizationParameter)));
        Assert.All(_handler.Requests, r => Assert.Equal("ListingSearch/1.0", r.UserAgent));
        Assert.Equal("application/xml", _handler.Requests[0].Accept);
        Assert.All(_handler.Requests.Skip(1), r => Assert.Equal("application/json", r.Accept));
    }

    [Fact]
    public async Task The_property_request_is_the_LS_5_5_request_without_an_orderby()
    {
        await Run(Config());
        var property = _handler.Requests[1].Query;
        Assert.Contains("$filter=ModificationTimestamp le 2026-12-09T15:00:00Z and (StandardStatus eq 'Active' or StandardStatus eq 'Pending')", property);
        Assert.DoesNotContain("ModificationTimestamp ge", property);   // first-load form: no lower bound
        Assert.Contains("$expand=Media($select=MediaKey,MediaURL,MediaCategory,Order,ShortDescription,ImageWidth,ImageHeight)", property);
        Assert.Contains("$top=200", property);
        Assert.DoesNotContain("&$orderby", property);   // none at the Property level; the one inside $expand is the media order
        Assert.Contains("$select=ListingKey&$top=1000", _handler.Requests[2].Query);
        Assert.Contains("$top=1000", _handler.Requests[2].Query);
        Assert.Contains("$filter=OpenHouseStartTime ge 2026-12-09T00:00:00Z", _handler.Requests[3].Query);
    }

    [Fact]
    public async Task Since_hours_adds_the_lower_bound_so_the_window_is_two_ended()
    {
        await Run(Config(), "Development", "--since-hours", "24");
        Assert.Contains("ModificationTimestamp ge 2026-12-08T15:00:00Z and ModificationTimestamp le 2026-12-09T15:00:00Z", _handler.Requests[1].Query);
    }

    [Fact]
    public async Task Fields_the_metadata_lacks_are_dropped_from_the_request_and_reported()
    {
        await Run(Config());
        var select = _handler.Requests[1].Query.Split('&').Single(p => p.StartsWith("$select=", StringComparison.Ordinal))["$select=".Length..].Split(',');
        Assert.DoesNotContain("ListOfficePhone", select);   // not in the fixture's $metadata
        Assert.Contains("ListPrice", select);
        var summary = ReadSummary();
        Assert.Contains("Requested fields missing from it (1): ListOfficePhone", summary);
        Assert.Contains("candidate display fields for the Details bag that exist: Heating, Cooling", summary);
        Assert.Contains("PrivateRemarks", summary);   // reported as offered but never requested
        Assert.DoesNotContain("PrivateRemarks", string.Join(",", select));
    }

    [Fact]
    public async Task The_results_land_under_dot_local_and_the_summary_answers_the_confirm_items()
    {
        await Run(Config());
        var files = OutputFiles().Select(Path.GetFileName).Order().ToList();
        Assert.Equal(["0-summary.txt", "1-metadata.xml", "2-property-page1.json", "3-keys-page1.json", "4-openhouse-page1.json"], files);
        Assert.All(OutputFiles(), f => Assert.Contains(Path.Combine(_root, ".local", "spark-probe"), f));

        var summary = ReadSummary();
        Assert.Contains("Property records on this page: 3 (asked for up to 200)", summary);
        Assert.Contains("@odata.nextLink: present, absolute URL on replication.sparkapi.com", summary);   // next-link form
        Assert.Contains("$skiptoken", summary);
        Assert.Contains("Media expanded on 3 of 3 records", summary);                                      // Media expansion
        Assert.Contains("Media fields seen (4 items): ImageHeight, ImageWidth, MediaKey, MediaURL, Order, ShortDescription", summary);
        Assert.Contains("URL-like media fields (resized variants would show here): MediaURL", summary);    // resized variants
        Assert.Contains("Photo hosts (for MediaHosts and the CSP): https://photos.example.com", summary);  // photo hosts
        Assert.Contains("Masked values (strings of only asterisks) seen in fields: ListAgentFullName, ListPrice", summary);   // masked form
        Assert.Contains("Masked form examples: ******** | *****", summary);
        Assert.Contains("ListOfficeName: non-empty on 2 of 3 records", summary);                           // names on Property
        Assert.Contains("ListAgentFullName: non-empty on 1 of 3 records", summary);
        Assert.Contains("OpenHouse field names: ListingKey, OpenHouseDate, OpenHouseEndTime, OpenHouseKey, OpenHouseRemarks, OpenHouseStartTime", summary);   // open-house names
        Assert.Contains("OpenHouseStartTime=2026-12-12T11:00:00-06:00", summary);                          // open-house time zone
        Assert.Contains("OpenHouseStartTime=2026-07-18T14:00:00;", summary);
    }

    [Fact]
    public async Task A_failing_feed_is_a_finding_not_a_crash_and_the_body_is_saved()
    {
        _handler.Override = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/Property", StringComparison.Ordinal)
            ? FakeFeedHandler.Json("{\"error\":{\"message\":\"top limit is 25\"}}", HttpStatusCode.BadRequest) : null;
        Assert.Equal(0, await Run(Config()));
        var summary = ReadSummary();
        Assert.Contains("-> 400 Bad Request", summary);
        Assert.Contains("The feed refused or failed this request", summary);
        Assert.Contains("top limit is 25", File.ReadAllText(OutputFiles().Single(f => f.EndsWith("2-property-page1.json", StringComparison.Ordinal))));
    }

    [Fact]
    public async Task A_network_failure_is_recorded_and_the_rest_still_runs()
    {
        _handler.Override = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/OpenHouse", StringComparison.Ordinal) ? throw new HttpRequestException("boom") : null;
        Assert.Equal(0, await Run(Config()));
        Assert.Contains("no answer: HttpRequestException", ReadSummary());
    }

    // ---- The token is never written ----

    [Fact]
    public async Task The_token_appears_in_no_file_and_no_console_line()
    {
        await Run(Config());
        Assert.DoesNotContain(FakeToken, _console.ToString());
        foreach (var file in OutputFiles()) Assert.DoesNotContain(FakeToken, File.ReadAllText(file));
    }

    [Fact]
    public async Task A_response_that_echoes_the_token_is_redacted_before_it_is_saved()
    {
        _handler.Override = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/OpenHouse", StringComparison.Ordinal)
            ? FakeFeedHandler.Json($"{{\"value\":[],\"echo\":\"{FakeToken}\"}}") : null;
        await Run(Config());
        foreach (var file in OutputFiles()) Assert.DoesNotContain(FakeToken, File.ReadAllText(file));
        Assert.Contains("[token]", File.ReadAllText(OutputFiles().Single(f => f.EndsWith("4-openhouse-page1.json", StringComparison.Ordinal))));
        Assert.DoesNotContain(FakeToken, _console.ToString());
    }

    private string ReadSummary() => File.ReadAllText(OutputFiles().Single(f => f.EndsWith("0-summary.txt", StringComparison.Ordinal)));
}

public class ResoRequestTests
{
    private static readonly ResoVendorProfile Spark = ResoVendorProfile.Spark;
    private const string Base = "https://replication.sparkapi.com/Version/3/Reso/OData/";

    [Fact]
    public void The_select_list_has_no_forbidden_field_and_no_duplicates()
    {
        foreach (var field in ResoRequests.PropertyFields)
            foreach (var fragment in ResoRequests.ForbiddenFragments)
                Assert.False(field.Contains(fragment, StringComparison.OrdinalIgnoreCase), $"{field} contains forbidden {fragment}");
        Assert.Equal(ResoRequests.PropertyFields.Count, ResoRequests.PropertyFields.Distinct().Count());
    }

    [Fact]
    public void The_select_list_is_the_listing_columns_plus_the_photo_fields_and_the_status_kept_in_details()
    {
        var listingColumns = typeof(ListingSearch.Web.Data.Listing).GetProperties().Select(p => p.Name).ToHashSet();
        var local = new[] { "Id", "SourceId", "Source", "Details", "PhotoCount", "PrimaryPhotoUrl", "Removed", "FirstSeenUtc", "LastSeenUtc", "TypeBucket", "PriceReduced", "AddressSlug", "Media", "OpenHouses",
            "UnitNumber", "NewConstructionYN",
            "LeaseAmountFrequency" };   // not in the ROAM (Spark) feed per the 2026-12-10 probe; LeaseAmountFrequency is added by Sources:{code}:LeaseFrequencyField
        var expected = listingColumns.Except(local).Concat(["PhotosChangeTimestamp", "PhotosCount", "MlsStatus"]).Order().ToList();
        Assert.Equal(expected, ResoRequests.PropertyFields.Order().ToList());
    }

    [Fact]
    public void A_first_load_names_only_the_upper_bound_and_an_incremental_poll_names_both()
    {
        var to = new DateTime(2026, 12, 9, 15, 0, 0, DateTimeKind.Utc);
        var first = Uri.UnescapeDataString(ResoRequests.ChangedListings(Spark, Base, ["ListingKey"], null, to, null, 200));
        Assert.Contains("$filter=ModificationTimestamp le 2026-12-09T15:00:00Z&", first);
        var window = Uri.UnescapeDataString(ResoRequests.ChangedListings(Spark, Base, ["ListingKey"], to.AddHours(-1), to, "(StandardStatus eq 'Active')", 200));
        Assert.Contains("$filter=ModificationTimestamp ge 2026-12-09T14:00:00Z and ModificationTimestamp le 2026-12-09T15:00:00Z and (StandardStatus eq 'Active')&", window);
        Assert.DoesNotContain("$orderby=", string.Join('&', window.Split('?')[1].Split('&').Where(p => !p.StartsWith("$expand", StringComparison.Ordinal))));
    }

    [Fact]
    public void The_status_filter_limits_sold_to_the_window_and_drops_anything_but_letters()
    {
        Assert.Equal("(StandardStatus eq 'Active' or StandardStatus eq 'Pending')", ResoRequests.StatusFilter(["Active", "Pending"], null));
        Assert.Equal("(StandardStatus eq 'Active' or (StandardStatus eq 'Closed' and CloseDate ge 2026-06-09))", ResoRequests.StatusFilter(["Active", "Closed"], new DateTime(2026, 6, 9)));
        Assert.Equal("(StandardStatus eq 'Coming Soon')", ResoRequests.StatusFilter(["Coming Soon"], null));
        Assert.Equal("(StandardStatus eq 'Active' or StandardStatus eq 'x or  eq  or ')", ResoRequests.StatusFilter(["Active", "x' or 1 eq 1 or '", "   ", ""], null));
        Assert.Equal(2, ResoRequests.StatusFilter(["x' or 1 eq 1 or '"], null)!.Count(c => c == '\''));   // the quotes are the clause's own, never the stored value's
        Assert.Null(ResoRequests.StatusFilter([], null));
    }

    [Fact]
    public void The_metadata_url_and_base_url_forms()
    {
        Assert.Equal(Base + "$metadata", ResoRequests.Metadata(Base));
        Assert.Equal(Base + "$metadata", ResoRequests.Metadata(Base.TrimEnd('/')));
        Assert.Equal(("Spark", "https://replication.sparkapi.com/Version/3/Reso/OData/"), (Spark.Name, Spark.DefaultBaseUrl));
        Assert.Equal(TimeSpan.FromMilliseconds(500), Spark.MinRequestSpacing);
        Assert.Same(Spark, ResoVendorProfile.Find("spark"));
        Assert.Null(ResoVendorProfile.Find("bridge"));
    }

    [Fact]
    public void Metadata_property_names_are_read_per_entity()
    {
        var xml = FakeFeedHandler.Fixture("metadata.xml");
        Assert.Contains("ListPrice", SparkProbe.EntityProperties(xml, "Property")!);
        Assert.DoesNotContain("ListPrice", SparkProbe.EntityProperties(xml, "OpenHouse")!);
        Assert.Null(SparkProbe.EntityProperties(xml, "Nothing"));
        Assert.Null(SparkProbe.EntityProperties("not xml", "Property"));
    }

    [Theory]
    [InlineData("*****", true)]
    [InlineData(" ** ", true)]
    [InlineData("", false)]
    [InlineData("12*", false)]
    [InlineData(null, false)]
    public void Masked_values_are_strings_of_only_asterisks(string? value, bool masked) => Assert.Equal(masked, SparkProbe.IsMasked(value));
}
