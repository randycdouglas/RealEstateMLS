using System.Text.Json;

namespace ListingSearch.Web.Listings.Reso;

/// <summary>
/// Maps one RESO <c>Property</c> or <c>OpenHouse</c> JSON object to the DTOs of LS 5.2 (LS 5.5 "Mapping"). Pure; unit tested against hand-written fixtures.
/// RESO names map one to one to LS 5.1. Text is cut to the column lengths so one long value cannot fail a whole batch of 200.
/// </summary>
public static class ResoListingMapper
{
    /// <summary>Why a record was not mapped. Counted by the provider, never fatal.</summary>
    public enum SkipReason { None, MissingKey, MissingMlsNumber, MissingStatus, MissingPrice, MissingModified }

    public sealed record Result(ListingRecord? Record, SkipReason Skipped)
    {
        /// <summary>Hosts of photo URLs left out because they are not in the source's MediaHosts list.</summary>
        public IReadOnlyList<string> DroppedMediaHosts { get; init; } = [];
    }

    public static Result MapListing(ResoVendorProfile profile, JsonElement p, IReadOnlySet<string>? mediaHosts = null, string? leaseFrequencyField = null)
    {
        string? T(string name, int max = int.MaxValue) => ResoValues.Text(profile, p, name, max);

        var key = T("ListingKey", 64);
        if (key is null) return new Result(null, SkipReason.MissingKey);
        var mls = T("ListingId", 40);
        if (mls is null) return new Result(null, SkipReason.MissingMlsNumber);
        var status = T("StandardStatus", 24);
        if (status is null) return new Result(null, SkipReason.MissingStatus);
        var price = ResoValues.Decimal(profile, p, "ListPrice");
        if (price is null) return new Result(null, SkipReason.MissingPrice);
        var modified = ResoValues.Utc(profile, p, "ModificationTimestamp");
        if (modified is null) return new Result(null, SkipReason.MissingModified);

        var dropped = new List<string>();
        var record = new ListingRecord
        {
            ListingKey = key, ListingId = mls, StandardStatus = status,
            PropertyType = T("PropertyType", 60), PropertySubType = T("PropertySubType", 60),
            ListPrice = price.Value,
            OriginalListPrice = ResoValues.Decimal(profile, p, "OriginalListPrice"),
            ClosePrice = ResoValues.Decimal(profile, p, "ClosePrice"),
            CloseDate = ResoValues.Utc(profile, p, "CloseDate"),
            OnMarketDate = ResoValues.Utc(profile, p, "OnMarketDate"),
            ModificationTimestamp = modified.Value,
            StreetNumber = T("StreetNumber", 30), StreetName = T("StreetName", 120), UnitNumber = T("UnitNumber", 30), UnparsedAddress = T("UnparsedAddress", 300),
            City = T("City", 100), StateOrProvince = T("StateOrProvince", 30), PostalCode = T("PostalCode", 12), CountyOrParish = T("CountyOrParish", 80), SubdivisionName = T("SubdivisionName", 120),
            Latitude = ResoValues.Double(profile, p, "Latitude"), Longitude = ResoValues.Double(profile, p, "Longitude"),
            BedroomsTotal = ResoValues.Int(profile, p, "BedroomsTotal"), BathroomsFull = ResoValues.Int(profile, p, "BathroomsFull"), BathroomsHalf = ResoValues.Int(profile, p, "BathroomsHalf"),
            BathroomsTotalDecimal = ResoValues.Decimal(profile, p, "BathroomsTotalDecimal"),
            LivingArea = ResoValues.Int(profile, p, "LivingArea"), LotSizeAcres = ResoValues.Decimal(profile, p, "LotSizeAcres"),
            YearBuilt = ResoValues.Int(profile, p, "YearBuilt"), StoriesTotal = ResoValues.Int(profile, p, "StoriesTotal"), GarageSpaces = ResoValues.Int(profile, p, "GarageSpaces"),
            WaterfrontYN = ResoValues.Bool(profile, p, "WaterfrontYN") ?? false,
            PoolPrivateYN = ResoValues.Bool(profile, p, "PoolPrivateYN") ?? false,
            NewConstructionYN = ResoValues.Bool(profile, p, "NewConstructionYN") ?? false,
            PublicRemarks = T("PublicRemarks"), Directions = T("Directions", 2000),
            ListOfficeName = T("ListOfficeName", 160), ListOfficeMlsId = T("ListOfficeMlsId", 60), ListOfficePhone = T("ListOfficePhone", 40),
            ListAgentFullName = T("ListAgentFullName", 160), ListAgentMlsId = T("ListAgentMlsId", 60),
            ListAgentEmail = T("ListAgentEmail", 200), ListAgentPreferredPhone = T("ListAgentPreferredPhone", 40),
            CoListOfficeName = T("CoListOfficeName", 160), CoListAgentFullName = T("CoListAgentFullName", 160), BuyerOfficeName = T("BuyerOfficeName", 160),
            VirtualTourURLUnbranded = HttpsOnly(T("VirtualTourURLUnbranded", 500)),
            // A flag the feed leaves out means the feed already filtered for internet display (it is an IDX feed); a flag it masks or garbles fails closed (hidden).
            InternetEntireListingDisplayYN = Flag(profile, p, "InternetEntireListingDisplayYN"),
            InternetAddressDisplayYN = Flag(profile, p, "InternetAddressDisplayYN"),
            TaxAnnualAmount = ResoValues.Decimal(profile, p, "TaxAnnualAmount"), AssociationFee = ResoValues.Decimal(profile, p, "AssociationFee"),
            AssociationFeeFrequency = T("AssociationFeeFrequency", 30),
            LeaseAmountFrequency = leaseFrequencyField is null ? null : T(leaseFrequencyField, 40),
            Details = DetailsJson(profile, p),
            Media = MapMedia(profile, p, mediaHosts, dropped)
        };
        return new Result(record, SkipReason.None) { DroppedMediaHosts = dropped };
    }

    /// <summary>An absent flag is true (the feed already filters); a present but masked or unreadable one is false.</summary>
    private static bool Flag(ResoVendorProfile profile, JsonElement p, string name)
    {
        var present = p.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null;
        if (!present) return true;
        return ResoValues.Bool(profile, p, name) ?? false;
    }

    private static string? HttpsOnly(string? url) => url is not null && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps ? url : null;

    /// <summary>The <c>Details</c> bag holds display-only fields; only <c>MlsStatus</c> is requested for it so far (LS 5.5 "Mapping").</summary>
    private static string? DetailsJson(ResoVendorProfile profile, JsonElement p)
    {
        var bag = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (ResoValues.Text(profile, p, "MlsStatus", 60) is { } mls) bag["MlsStatus"] = mls;
        return bag.Count == 0 ? null : JsonSerializer.Serialize(bag);
    }

    private static List<MediaRecord> MapMedia(ResoVendorProfile profile, JsonElement p, IReadOnlySet<string>? mediaHosts, List<string> dropped)
    {
        var media = new List<MediaRecord>();
        if (!p.TryGetProperty("Media", out var array) || array.ValueKind != JsonValueKind.Array) return media;
        var index = 0;
        foreach (var item in array.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object))
        {
            // ROAM's Media mixes photos with tours, documents and videos (probe 2026-12-10); keep only images.
            var category = ResoValues.Text(profile, item, "MediaCategory", 60);
            var isImage = category is null || category.Equals("Photo", StringComparison.OrdinalIgnoreCase) || category.Equals("Floor Plan", StringComparison.OrdinalIgnoreCase);
            var url = isImage ? HttpsOnly(ResoValues.Text(profile, item, "MediaURL", 500)) : null;
            if (url is not null && mediaHosts is { Count: > 0 } && Uri.TryCreate(url, UriKind.Absolute, out var parsed) && !mediaHosts.Contains(parsed.Host))
            {
                dropped.Add(parsed.Host);
                url = null;
            }
            if (url is null) { index++; continue; }
            media.Add(new MediaRecord(ResoValues.Int(profile, item, "Order") ?? index, url, ResoValues.Text(profile, item, "ShortDescription", 300),
                ResoValues.Int(profile, item, "ImageWidth"), ResoValues.Int(profile, item, "ImageHeight")));
            index++;
        }
        return media.OrderBy(m => m.Order).ToList();
    }

    /// <summary>One open house; null when the key, the listing or either time is missing or unreadable.</summary>
    public static OpenHouseRecord? MapOpenHouse(ResoVendorProfile profile, JsonElement o, TimeZoneInfo zone)
    {
        var key = ResoValues.Text(profile, o, "OpenHouseKey", 80);
        var listing = ResoValues.Text(profile, o, "ListingKey", 64);
        if (key is null || listing is null) return null;
        var date = ResoValues.Text(profile, o, "OpenHouseDate") is { } d && DateTime.TryParse(d, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day) ? day.Date : (DateTime?)null;
        var start = ResoValues.LocalOrExact(profile, o, "OpenHouseStartTime", date, zone);
        var end = ResoValues.LocalOrExact(profile, o, "OpenHouseEndTime", date, zone);
        if (start is null || end is null || end <= start) return null;
        return new OpenHouseRecord(key, listing, start.Value, end.Value, ResoValues.Text(profile, o, "OpenHouseRemarks", 500));
    }
}
