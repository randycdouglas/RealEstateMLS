using ListingSearch.Web.Common;
using ListingSearch.Web.Data;

namespace ListingSearch.Web.Listings;

/// <summary>The pure upsert mapping (record to entity) and the derived columns (LS 5.3). Unit tested.</summary>
public static class ListingMapper
{
    /// <summary>Copies every feed field and recomputes the derived columns. Media rows are replaced separately by the sync service.</summary>
    public static void Apply(Listing l, ListingRecord r, DateTime nowUtc)
    {
        l.ListingKey = r.ListingKey; l.ListingId = r.ListingId; l.StandardStatus = r.StandardStatus;
        l.PropertyType = r.PropertyType; l.PropertySubType = r.PropertySubType;
        l.ListPrice = r.ListPrice; l.OriginalListPrice = r.OriginalListPrice; l.ClosePrice = r.ClosePrice; l.CloseDate = r.CloseDate;
        l.OnMarketDate = r.OnMarketDate; l.ModificationTimestamp = r.ModificationTimestamp;
        l.StreetNumber = r.StreetNumber; l.StreetName = r.StreetName; l.UnitNumber = r.UnitNumber; l.UnparsedAddress = r.UnparsedAddress;
        l.City = r.City; l.StateOrProvince = r.StateOrProvince; l.PostalCode = r.PostalCode; l.CountyOrParish = r.CountyOrParish; l.SubdivisionName = r.SubdivisionName;
        // Coordinates of 0,0 are treated as absent.
        var hasCoordinates = r.Latitude is not null && r.Longitude is not null && !(r.Latitude == 0 && r.Longitude == 0);
        l.Latitude = hasCoordinates ? r.Latitude : null; l.Longitude = hasCoordinates ? r.Longitude : null;
        l.BedroomsTotal = r.BedroomsTotal; l.BathroomsFull = r.BathroomsFull; l.BathroomsHalf = r.BathroomsHalf; l.BathroomsTotalDecimal = r.BathroomsTotalDecimal;
        l.LivingArea = r.LivingArea; l.LotSizeAcres = r.LotSizeAcres; l.YearBuilt = r.YearBuilt; l.StoriesTotal = r.StoriesTotal; l.GarageSpaces = r.GarageSpaces;
        l.WaterfrontYN = r.WaterfrontYN; l.PoolPrivateYN = r.PoolPrivateYN; l.NewConstructionYN = r.NewConstructionYN;
        l.PublicRemarks = r.PublicRemarks; l.Directions = r.Directions;
        l.ListOfficeName = r.ListOfficeName; l.ListOfficeMlsId = r.ListOfficeMlsId; l.ListOfficePhone = r.ListOfficePhone;
        l.ListAgentFullName = r.ListAgentFullName; l.ListAgentMlsId = r.ListAgentMlsId;
        l.ListAgentEmail = r.ListAgentEmail; l.ListAgentPreferredPhone = r.ListAgentPreferredPhone;
        l.CoListOfficeName = r.CoListOfficeName; l.CoListAgentFullName = r.CoListAgentFullName; l.BuyerOfficeName = r.BuyerOfficeName;
        l.VirtualTourURLUnbranded = r.VirtualTourURLUnbranded;
        l.InternetEntireListingDisplayYN = r.InternetEntireListingDisplayYN; l.InternetAddressDisplayYN = r.InternetAddressDisplayYN;
        l.TaxAnnualAmount = r.TaxAnnualAmount; l.AssociationFee = r.AssociationFee; l.AssociationFeeFrequency = r.AssociationFeeFrequency;
        l.LeaseAmountFrequency = r.LeaseAmountFrequency;
        l.Details = r.Details;
        var ordered = r.Media.OrderBy(m => m.Order).ToList();
        l.PhotoCount = ordered.Count;
        l.PrimaryPhotoUrl = ordered.FirstOrDefault()?.Url;

        l.TypeBucket = TypeBucket(r.PropertyType, r.PropertySubType);
        l.PriceReduced = PriceReduced(r.ListPrice, r.OriginalListPrice);
        l.AddressSlug = AddressSlug(r);
        l.Removed = false;
        l.LastSeenUtc = nowUtc;
        if (l.FirstSeenUtc == default) l.FirstSeenUtc = nowUtc;
    }

    /// <summary>The <c>type</c> filter value: house, condo, townhouse, multi, land, mobile, commercial or rental.</summary>
    public static string TypeBucket(string? propertyType, string? propertySubType)
    {
        var t = (propertyType ?? "").ToLowerInvariant();
        var s = (propertySubType ?? "").ToLowerInvariant();
        bool Has(string text, params string[] needles) => needles.Any(text.Contains);
        if (Has(t, "lease", "rental")) return "rental";
        if (Has(t, "land", "lot")) return "land";
        if (Has(t, "commercial", "business")) return "commercial";
        if (Has(t, "income") || Has(s, "duplex", "triplex", "quadruplex", "multi")) return "multi";
        if (Has(s, "mobile", "manufactured")) return "mobile";
        if (Has(s, "condo")) return "condo";
        if (Has(s, "townhouse", "townhome")) return "townhouse";
        return "house";
    }

    public static bool PriceReduced(decimal listPrice, decimal? originalListPrice) => originalListPrice is > 0 && listPrice < originalListPrice;

    /// <summary>Decorative address slug for detail URLs: "123-main-st-houma-la-70360". Empty when the record has no street.</summary>
    public static string AddressSlug(ListingRecord r)
    {
        if (string.IsNullOrWhiteSpace(r.StreetName) && string.IsNullOrWhiteSpace(r.UnparsedAddress)) return "";
        return string.IsNullOrWhiteSpace(r.StreetName)
            ? Slug.Make(r.UnparsedAddress)
            : Slug.Make(r.StreetNumber, r.StreetName, r.UnitNumber, r.City, r.StateOrProvince, r.PostalCode);
    }
}
