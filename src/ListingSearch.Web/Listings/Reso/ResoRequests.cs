using System.Globalization;
using System.Text;

namespace ListingSearch.Web.Listings.Reso;

/// <summary>
/// The requests of LS 5.5, built in one place so the probe and the provider cannot drift apart. Pure functions; no network.
/// </summary>
public static class ResoRequests
{
    /// <summary>
    /// The <c>$select</c> list for <c>Property</c>: exactly the <c>Listing</c> columns of LS 5.1 that a feed supplies, plus <c>PhotosChangeTimestamp</c> and <c>PhotosCount</c>
    /// and <c>MlsStatus</c> (kept in the <c>Details</c> bag, LS 5.5 "Mapping"). A new display field is added here on purpose, never inferred (LS 5.1, last paragraph).
    /// </summary>
    public static readonly IReadOnlyList<string> PropertyFields =
    [
        "ListingKey", "ListingId", "StandardStatus", "MlsStatus", "PropertyType", "PropertySubType",
        "ListPrice", "OriginalListPrice", "ClosePrice", "CloseDate", "OnMarketDate", "ModificationTimestamp",
        "StreetNumber", "StreetName", "UnparsedAddress", "City", "StateOrProvince", "PostalCode", "CountyOrParish", "SubdivisionName",
        "Latitude", "Longitude",
        "BedroomsTotal", "BathroomsFull", "BathroomsHalf", "BathroomsTotalDecimal", "LivingArea", "LotSizeAcres", "YearBuilt", "StoriesTotal", "GarageSpaces",
        "WaterfrontYN", "PoolPrivateYN",
        "PublicRemarks", "Directions",
        "ListOfficeName", "ListOfficeMlsId", "ListOfficePhone", "ListAgentFullName", "ListAgentMlsId", "ListAgentEmail", "ListAgentPreferredPhone", "CoListOfficeName", "CoListAgentFullName", "BuyerOfficeName",
        "VirtualTourURLUnbranded", "InternetEntireListingDisplayYN", "InternetAddressDisplayYN",
        "TaxAnnualAmount", "AssociationFee", "AssociationFeeFrequency",
        "PhotosChangeTimestamp", "PhotosCount"
    ];

    /// <summary>Fields that are never requested, whatever a feed offers (LS 5.1): private or agent-only remarks, showing instructions, lockbox and access details, owner names, offers of compensation.</summary>
    public static readonly IReadOnlyList<string> ForbiddenFragments =
    [
        "PrivateRemarks", "PrivateOfficeRemarks", "ShowingInstructions", "ShowingContact", "ShowingRequirements", "AgentRemarks", "LockBox", "LockBoxType", "LockBoxLocation",
        "AccessCode", "OccupantName", "OccupantPhone", "OwnerName", "OwnerPhone", "Compensation", "BuyerAgencyCompensation", "SubAgencyCompensation", "TransactionBrokerCompensation"
    ];

    /// <summary>Candidate display fields the probe checks against <c>$metadata</c> so the architect can decide what feeds the <c>Details</c> bag. Never requested by the provider.</summary>
    public static readonly IReadOnlyList<string> CandidateDetailFields =
    [
        "Heating", "Cooling", "Flooring", "Appliances", "FireplaceYN", "FireplaceFeatures", "Roof", "ConstructionMaterials", "FoundationDetails", "Fencing",
        "ElementarySchool", "MiddleOrJuniorSchool", "HighSchool", "ArchitecturalStyle", "View", "WaterfrontFeatures", "PoolFeatures", "Utilities", "Sewer", "WaterSource"
    ];

    public static string Select(IEnumerable<string> fields) => string.Join(',', fields);

    public static string Timestamp(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>
    /// <c>(StandardStatus eq 'Active' or ...)</c>. When <paramref name="soldCutoffUtc"/> is given, <c>Closed</c> is limited to listings that closed on or after that day.
    /// Status words are letters and spaces only; anything else is dropped, so a stored value can never alter the query.
    /// </summary>
    public static string? StatusFilter(IEnumerable<string> statuses, DateTime? soldCutoffUtc)
    {
        var clauses = new List<string>();
        foreach (var raw in statuses)
        {
            var status = new string((raw ?? "").Trim().Where(c => char.IsLetter(c) || c == ' ').ToArray());
            if (status.Length == 0) continue;
            clauses.Add(status.Equals("Closed", StringComparison.OrdinalIgnoreCase) && soldCutoffUtc is { } since
                ? $"(StandardStatus eq 'Closed' and CloseDate ge {since.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)})"
                : $"StandardStatus eq '{status}'");
        }
        return clauses.Count == 0 ? null : "(" + string.Join(" or ", clauses) + ")";
    }

    /// <summary>
    /// <c>(CountyOrParish eq 'Lafourche' or CountyOrParish eq 'St. Mary')</c>, or null for no names. Characters outside the allowed set are dropped and an apostrophe is doubled,
    /// so a stored name can never alter the query.
    /// </summary>
    public static string? CountyFilter(IEnumerable<string>? names)
    {
        var clauses = new List<string>();
        foreach (var raw in names ?? [])
        {
            var name = new string((raw ?? "").Trim().Where(AreaFilter.Allowed).ToArray()).Replace("'", "''");
            if (name.Length > 0) clauses.Add($"CountyOrParish eq '{name}'");
        }
        return clauses.Count == 0 ? null : "(" + string.Join(" or ", clauses) + ")";
    }

    /// <summary>Joins the non-null filters with <c> and </c>; null when none.</summary>
    public static string? And(params string?[] filters)
    {
        var parts = filters.Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
        return parts.Count == 0 ? null : string.Join(" and ", parts);
    }

    /// <summary>The first page of changed listings (LS 5.5): both ends of the window when a lower bound exists; a first load names only the upper one. No <c>$orderby</c>.</summary>
    public static string ChangedListings(ResoVendorProfile profile, string baseUrl, IEnumerable<string> fields, DateTime? fromUtc, DateTime toUtc, string? statusFilter, int pageSize)
    {
        var filter = new StringBuilder();
        if (fromUtc is { } from) filter.Append("ModificationTimestamp ge ").Append(Timestamp(from)).Append(" and ");
        filter.Append("ModificationTimestamp le ").Append(Timestamp(toUtc));
        if (statusFilter is not null) filter.Append(" and ").Append(statusFilter);
        var query = new List<(string, string)> { ("$filter", filter.ToString()), ("$select", Select(fields)) };
        if (profile.ExpandsMedia) query.Add(("$expand", profile.MediaExpand));
        query.Add(("$top", pageSize.ToString(CultureInfo.InvariantCulture)));
        return Join(baseUrl, "Property", query);
    }

    /// <summary>The key stream: <c>Property?$select=ListingKey{ and status filter}&amp;$top=1000</c>.</summary>
    public static string CurrentKeys(ResoVendorProfile profile, string baseUrl, string? statusFilter)
    {
        var query = new List<(string, string)>();
        if (statusFilter is not null) query.Add(("$filter", statusFilter));
        query.Add(("$select", "ListingKey"));
        query.Add(("$top", profile.KeyPageSize.ToString(CultureInfo.InvariantCulture)));
        return Join(baseUrl, "Property", query);
    }

    /// <summary>Upcoming open houses: <c>OpenHouse?$filter=OpenHouseStartTime ge {nowUtc}&amp;$select=...&amp;$top=200</c>.</summary>
    public static string UpcomingOpenHouses(ResoVendorProfile profile, string baseUrl, DateTime todayUtc, IEnumerable<string>? fields = null) =>
        Join(baseUrl, "OpenHouse",
        [
            ("$filter", "OpenHouseStartTime ge " + todayUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)),
            ("$select", fields is null ? profile.OpenHouseSelect : Select(fields)),
            ("$top", profile.OpenHousePageSize.ToString(CultureInfo.InvariantCulture))
        ]);

    public static string Metadata(string baseUrl) => EnsureSlash(baseUrl) + "$metadata";

    private static string EnsureSlash(string baseUrl) => baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/";

    private static string Join(string baseUrl, string resource, IEnumerable<(string Name, string Value)> query) =>
        EnsureSlash(baseUrl) + resource + "?" + string.Join('&', query.Select(q => q.Name + "=" + Escape(q.Value)));

    /// <summary>Percent-encodes a query value but keeps the OData punctuation (<c>$ ( ) , ; : = '</c>) readable, as OData clients send it.</summary>
    private static string Escape(string value) => Uri.EscapeDataString(value)
        .Replace("%24", "$").Replace("%28", "(").Replace("%29", ")").Replace("%2C", ",").Replace("%3B", ";").Replace("%3A", ":").Replace("%3D", "=").Replace("%27", "'");
}
