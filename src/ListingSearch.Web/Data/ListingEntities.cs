namespace ListingSearch.Web.Data;

public enum ListingProviderKind { Sample, ResoWebApi }

public enum MediaMode { RemoteUrl, LocalFile }

/// <summary>An MLS feed (LS 5.1). Listings belong to a source, not to a tenant; tenants subscribe through <see cref="TenantSource"/>. The rest of the compliance profile arrives in L5.</summary>
public class ListingSource
{
    public int Id { get; set; }
    /// <summary>Unique; names the <c>Sources:{code}</c> configuration section.</summary>
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public ListingProviderKind ProviderKind { get; set; }
    public bool IsSample { get; set; }
    public bool Enabled { get; set; } = true;
    public int SyncIntervalMinutes { get; set; } = 60;
    public DateTime? ModificationCursorUtc { get; set; }
    public DateTime? LastSyncStartedUtc { get; set; }
    public DateTime? LastSuccessfulSyncUtc { get; set; }
    public DateTime? LastReconcileUtc { get; set; }
    /// <summary>The sync lock: set while a pass runs and refreshed after every batch; a lock not refreshed for two hours is stale (LS 5.3 step 6).</summary>
    public DateTime? SyncLockUtc { get; set; }
    public string? LastError { get; set; }
    public MediaMode MediaMode { get; set; }

    // Compliance columns needed now (LS 8); the others arrive in L5.
    /// <summary>Comma list of <c>StandardStatus</c> values that may be shown. Also what a real feed is synced with.</summary>
    public string DisplayableStatuses { get; set; } = "Active";
    /// <summary>Null switches the staleness rule off (the sample source uses that).</summary>
    public int? MaxDataAgeHours { get; set; }
    public int MaxResultsPerSearch { get; set; } = 500;
}

/// <summary>A tenant's subscription to a source (LS 2.1). Tenant-owned: carries <c>TenantId</c> and a query filter on the context scope.</summary>
public class TenantSource
{
    public int TenantId { get; set; }
    public Tenant Tenant { get; set; } = null!;
    public int SourceId { get; set; }
    public ListingSource Source { get; set; } = null!;
    public int Priority { get; set; }
}

/// <summary>A listing in RESO Data Dictionary names (LS 5.1). Unique by (<see cref="SourceId"/>, <see cref="ListingKey"/>).</summary>
public class Listing
{
    public int Id { get; set; }
    public int SourceId { get; set; }
    public ListingSource Source { get; set; } = null!;
    public string ListingKey { get; set; } = "";
    /// <summary>The MLS number.</summary>
    public string ListingId { get; set; } = "";
    public string StandardStatus { get; set; } = "";
    public string? PropertyType { get; set; }
    public string? PropertySubType { get; set; }
    public decimal ListPrice { get; set; }
    public decimal? OriginalListPrice { get; set; }
    public decimal? ClosePrice { get; set; }
    public DateTime? CloseDate { get; set; }
    public DateTime? OnMarketDate { get; set; }
    public DateTime ModificationTimestamp { get; set; }
    public string? StreetNumber { get; set; }
    public string? StreetName { get; set; }
    public string? UnitNumber { get; set; }
    public string? UnparsedAddress { get; set; }
    public string? City { get; set; }
    public string? StateOrProvince { get; set; }
    public string? PostalCode { get; set; }
    public string? CountyOrParish { get; set; }
    public string? SubdivisionName { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public int? BedroomsTotal { get; set; }
    public int? BathroomsFull { get; set; }
    public int? BathroomsHalf { get; set; }
    public decimal? BathroomsTotalDecimal { get; set; }
    public int? LivingArea { get; set; }
    public decimal? LotSizeAcres { get; set; }
    public int? YearBuilt { get; set; }
    public int? StoriesTotal { get; set; }
    public int? GarageSpaces { get; set; }
    public bool WaterfrontYN { get; set; }
    public bool PoolPrivateYN { get; set; }
    public bool NewConstructionYN { get; set; }
    public string? PublicRemarks { get; set; }
    public string? Directions { get; set; }
    public string? ListOfficeName { get; set; }
    public string? ListOfficeMlsId { get; set; }
    public string? ListOfficePhone { get; set; }
    public string? ListAgentFullName { get; set; }
    public string? ListAgentMlsId { get; set; }
    public string? CoListOfficeName { get; set; }
    public string? CoListAgentFullName { get; set; }
    public string? BuyerOfficeName { get; set; }
    public string? VirtualTourURLUnbranded { get; set; }
    public bool InternetEntireListingDisplayYN { get; set; } = true;
    public bool InternetAddressDisplayYN { get; set; } = true;
    public decimal? TaxAnnualAmount { get; set; }
    public decimal? AssociationFee { get; set; }
    public string? AssociationFeeFrequency { get; set; }
    /// <summary>JSON bag for display-only fields (heating, cooling, flooring, roof, schools, flood zone, features).</summary>
    public string? Details { get; set; }
    public int PhotoCount { get; set; }
    public string? PrimaryPhotoUrl { get; set; }
    /// <summary>Soft delete: the feed no longer exposes this listing.</summary>
    public bool Removed { get; set; }
    public DateTime FirstSeenUtc { get; set; }
    public DateTime LastSeenUtc { get; set; }

    // Derived on upsert.
    /// <summary>The value of the <c>type</c> filter this listing answers to.</summary>
    public string TypeBucket { get; set; } = "house";
    public bool PriceReduced { get; set; }
    public string AddressSlug { get; set; } = "";

    public List<ListingMedia> Media { get; set; } = [];
    public List<OpenHouse> OpenHouses { get; set; } = [];
}

public class ListingMedia
{
    public int Id { get; set; }
    public int ListingId { get; set; }
    public Listing Listing { get; set; } = null!;
    public int Order { get; set; }
    /// <summary>Root-relative for LocalFile sources, absolute https for RemoteUrl sources.</summary>
    public string Url { get; set; } = "";
    public string? Caption { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
}

public class OpenHouse
{
    public int Id { get; set; }
    public int ListingId { get; set; }
    public Listing Listing { get; set; } = null!;
    public string OpenHouseKey { get; set; } = "";
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public string? Remarks { get; set; }
}

public class SyncRun
{
    public int Id { get; set; }
    public int SourceId { get; set; }
    public ListingSource Source { get; set; } = null!;
    public DateTime StartedUtc { get; set; }
    public DateTime? FinishedUtc { get; set; }
    /// <summary>Running, Success or Failed.</summary>
    public string Outcome { get; set; } = "Running";
    public int Fetched { get; set; }
    public int Inserted { get; set; }
    public int Updated { get; set; }
    public int Removed { get; set; }
    /// <summary>HTTP requests made to the feed; 0 for the sample provider.</summary>
    public int Requests { get; set; }
    public string? Error { get; set; }
}
