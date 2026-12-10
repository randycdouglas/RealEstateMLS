namespace ListingSearch.Web.Listings.Reso;

/// <summary>
/// What differs by RESO Web API vendor (LS 5.5): base URL shape, page sizes, whether a time window needs both bounds, whether <c>Media</c> expands,
/// the open-house query and the request budget. <see cref="Spark"/> is the only profile built; Bridge and Trestle are added the same way when a second MLS needs them.
/// </summary>
public sealed record ResoVendorProfile
{
    public required string Name { get; init; }
    /// <summary>The documented base for replication keys (LS 5.5 "docs"). Overridable by <c>Sources:{code}:BaseUrl</c>.</summary>
    public required string DefaultBaseUrl { get; init; }
    /// <summary>Host-name suffix the access token may be sent to. A configured base URL outside it is refused, so a typo can never send the token elsewhere.</summary>
    public required string TrustedHostSuffix { get; init; }
    /// <summary>Default <c>$top</c> for listing pages with media expanded (<c>Sources:{code}:PageSize</c> overrides).</summary>
    public int ListingPageSize { get; init; } = 200;
    /// <summary>The key stream always uses this page size.</summary>
    public int KeyPageSize { get; init; } = 1000;
    public int OpenHousePageSize { get; init; } = 200;
    /// <summary>A poll always names both ends of its window (docs). The provider therefore always sends the upper bound; a first load omits the lower one.</summary>
    public bool WindowRequiresBothBounds { get; init; } = true;
    /// <summary>Whether <c>Media</c> is expanded on <c>Property</c> (one request per page instead of one per listing).</summary>
    public bool ExpandsMedia { get; init; } = true;
    /// <summary>The <c>$expand</c> clause for media.</summary>
    public string MediaExpand { get; init; } = "Media($select=MediaKey,MediaURL,MediaCategory,Order,ShortDescription,ImageWidth,ImageHeight)";
    public string OpenHouseSelect { get; init; } = "OpenHouseKey,ListingKey,OpenHouseStartTime,OpenHouseEndTime,OpenHouseRemarks";
    /// <summary>The IANA zone open-house times are converted from when the feed delivers local times (confirm; LS 5.5).</summary>
    public string LocalTimeZoneId { get; init; } = "America/Chicago";
    /// <summary>Spark's IDX limit is 1,500 requests per five minutes; the provider stays well under it (LS 5.5).</summary>
    public int MaxRequestsPerFiveMinutes { get; init; } = 600;
    /// <summary>Failures (HTTP 429, 5xx, timeouts) are retried this many times before the pass fails.</summary>
    public int RetryAttempts { get; init; } = 3;
    public TimeSpan RetryBaseDelay { get; init; } = TimeSpan.FromSeconds(2);
    public int DefaultMaxRequestsPerDay { get; init; } = 2000;
    /// <summary>Whether the feed accepts <c>CountyOrParish eq</c> in <c>$filter</c>. When it answers 400 for it, set false: the ingest guard then does the work (L10-A 2.4).</summary>
    public bool FiltersByCounty { get; init; } = true;
    public string UserAgent { get; init; } = "ListingSearch/1.0";
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(100);

    /// <summary>The smallest gap between requests that keeps a pass under <see cref="MaxRequestsPerFiveMinutes"/>.</summary>
    public TimeSpan MinRequestSpacing => TimeSpan.FromMinutes(5) / MaxRequestsPerFiveMinutes;

    /// <summary>The masked-value rule: a string made only of asterisks is how a key is denied a value (LS 5.5, to be confirmed by the probe).</summary>
    public bool IsMasked(string? value) => !string.IsNullOrWhiteSpace(value) && value.Trim().All(c => c == '*');

    public static readonly ResoVendorProfile Spark = new()
    {
        Name = "Spark",
        DefaultBaseUrl = "https://replication.sparkapi.com/Version/3/Reso/OData/",
        TrustedHostSuffix = "sparkapi.com"
    };

    public static ResoVendorProfile? Find(string? name) =>
        string.Equals(name, Spark.Name, StringComparison.OrdinalIgnoreCase) ? Spark : null;
}
