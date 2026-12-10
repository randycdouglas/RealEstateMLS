using ListingSearch.Web.Data;

namespace ListingSearch.Web.Listings;

/// <summary>What a provider may know about the source it serves: nothing about EF, tenants or pages (LS 5.2).</summary>
/// <param name="SoldDisplayMonths">How far back closed listings may go; a feed that filters by status limits <c>Closed</c> to it (LS 5.5).</param>
/// <param name="CountiesOrParishes">The listing area: parish names the feed is asked for, and the ingest guard keeps only these. Null or empty means everywhere (L10-A).</param>
/// <param name="RequestsToday">Requests earlier passes of this source already made since 00:00 UTC, for a feed with a daily request cap.</param>
public sealed record ListingSourceInfo(int Id, string Code, string Name, ListingProviderKind Kind, MediaMode MediaMode, IReadOnlyList<string> DisplayableStatuses, bool IsSample,
    int? SoldDisplayMonths = null, int RequestsToday = 0, IReadOnlyList<string>? CountiesOrParishes = null);

public interface IListingProvider
{
    ListingProviderKind Kind { get; }

    /// <summary>
    /// Listings whose ModificationTimestamp lies in [modifiedFromUtc, modifiedToUtc] (no lower bound when null: the whole feed), in pages, in NO guaranteed order.
    /// Each record is already mapped to the RESO-shaped DTO, media included.
    /// </summary>
    IAsyncEnumerable<ListingBatch> FetchChangedAsync(ListingSourceInfo source, DateTime? modifiedFromUtc, DateTime modifiedToUtc, CancellationToken ct);

    /// <summary>Every ListingKey the feed currently exposes for display. Used to detect removals.</summary>
    IAsyncEnumerable<string> FetchCurrentKeysAsync(ListingSourceInfo source, CancellationToken ct);

    /// <summary>Every open house that has not ended yet, for the whole source.</summary>
    IAsyncEnumerable<OpenHouseRecord> FetchUpcomingOpenHousesAsync(ListingSourceInfo source, CancellationToken ct);
}

/// <param name="Requests">HTTP requests made to the feed to produce this batch (retries included).</param>
/// <param name="Skipped">Records the feed delivered that could not be shown or stored (a masked price, for example); counted, never fatal.</param>
/// <param name="OutOfArea">Records left out because their parish is not in the source's listing area; counted, never fatal.</param>
/// <param name="Excluded">Records left out on purpose by the source's property-type rule (<c>Sources:{code}:ExcludePropertyTypes</c>); counted, never fatal.</param>
public sealed record ListingBatch(IReadOnlyList<ListingRecord> Listings, int Requests, int Skipped = 0, int Excluded = 0, int OutOfArea = 0);

/// <summary>
/// Implemented by a provider that counts every request it makes, key and open-house streams included, so <c>SyncRun.Requests</c> is the real number (LS 5.5).
/// <see cref="TakeRequests"/> returns what the source used since the last call and resets it.
/// </summary>
public interface IFeedRequestMeter
{
    int TakeRequests(string sourceCode);
}

public sealed record MediaRecord(int Order, string Url, string? Caption, int? Width, int? Height);

public sealed record OpenHouseRecord(string OpenHouseKey, string ListingKey, DateTime StartUtc, DateTime EndUtc, string? Remarks);

/// <summary>One listing as a feed delivers it, in RESO names. Never includes the fields LS 5.1 forbids (private remarks, showing instructions, compensation).</summary>
public sealed record ListingRecord
{
    public required string ListingKey { get; init; }
    public required string ListingId { get; init; }
    public required string StandardStatus { get; init; }
    public string? PropertyType { get; init; }
    public string? PropertySubType { get; init; }
    public decimal ListPrice { get; init; }
    public decimal? OriginalListPrice { get; init; }
    public decimal? ClosePrice { get; init; }
    public DateTime? CloseDate { get; init; }
    public DateTime? OnMarketDate { get; init; }
    public DateTime ModificationTimestamp { get; init; }
    public string? StreetNumber { get; init; }
    public string? StreetName { get; init; }
    public string? UnitNumber { get; init; }
    public string? UnparsedAddress { get; init; }
    public string? City { get; init; }
    public string? StateOrProvince { get; init; }
    public string? PostalCode { get; init; }
    public string? CountyOrParish { get; init; }
    public string? SubdivisionName { get; init; }
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    public int? BedroomsTotal { get; init; }
    public int? BathroomsFull { get; init; }
    public int? BathroomsHalf { get; init; }
    public decimal? BathroomsTotalDecimal { get; init; }
    public int? LivingArea { get; init; }
    public decimal? LotSizeAcres { get; init; }
    public int? YearBuilt { get; init; }
    public int? StoriesTotal { get; init; }
    public int? GarageSpaces { get; init; }
    public bool WaterfrontYN { get; init; }
    public bool PoolPrivateYN { get; init; }
    public bool NewConstructionYN { get; init; }
    public string? PublicRemarks { get; init; }
    public string? Directions { get; init; }
    public string? ListOfficeName { get; init; }
    public string? ListOfficeMlsId { get; init; }
    public string? ListOfficePhone { get; init; }
    public string? ListAgentFullName { get; init; }
    public string? ListAgentMlsId { get; init; }
    public string? ListAgentEmail { get; init; }
    public string? ListAgentPreferredPhone { get; init; }
    public string? CoListOfficeName { get; init; }
    public string? CoListAgentFullName { get; init; }
    public string? BuyerOfficeName { get; init; }
    public string? VirtualTourURLUnbranded { get; init; }
    public bool InternetEntireListingDisplayYN { get; init; } = true;
    public bool InternetAddressDisplayYN { get; init; } = true;
    public decimal? TaxAnnualAmount { get; init; }
    public decimal? AssociationFee { get; init; }
    public string? AssociationFeeFrequency { get; init; }
    public string? LeaseAmountFrequency { get; init; }
    public string? Details { get; init; }
    public IReadOnlyList<MediaRecord> Media { get; init; } = [];
}
