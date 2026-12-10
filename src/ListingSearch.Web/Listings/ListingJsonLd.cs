using System.Globalization;
using System.Text.Json.Nodes;

namespace ListingSearch.Web.Listings;

/// <summary>
/// The schema.org description of a listing page (L16 4.5), built only from what the page shows: a RealEstateListing whose main entity is a Residence and whose offer
/// carries the price and the listing office. A withheld address contributes no address and no coordinates. Pure.
/// The default JSON encoder escapes angle brackets, so no value can close the script element it is written into.
/// </summary>
public static class ListingJsonLd
{
    public static string Build(ListingDetailModel l, string canonicalUrl, string title, string? imageUrl)
    {
        var listing = new JsonObject
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "RealEstateListing",
            ["url"] = canonicalUrl,
            ["name"] = title,
        };
        if (l.OnMarketDate is { } posted) listing["datePosted"] = posted.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(imageUrl)) listing["image"] = imageUrl;

        var home = new JsonObject { ["@type"] = "Residence" };
        if (!l.AddressWithheld && l.Street is { } street)
        {
            var address = new JsonObject { ["@type"] = "PostalAddress", ["streetAddress"] = street };
            if (!string.IsNullOrWhiteSpace(l.City)) address["addressLocality"] = l.City;
            home["address"] = address;
        }
        if (l.Latitude is { } lat && l.Longitude is { } lon)
            home["geo"] = new JsonObject { ["@type"] = "GeoCoordinates", ["latitude"] = lat, ["longitude"] = lon };
        if (l.Beds is { } beds) home["numberOfBedrooms"] = beds;
        if (l.Baths is { } baths) home["numberOfBathroomsTotal"] = baths;
        if (l.Sqft is { } sqft) home["floorSize"] = new JsonObject { ["@type"] = "QuantitativeValue", ["value"] = sqft, ["unitCode"] = "FTK" };
        listing["mainEntity"] = home;

        if (l.Price > 0)
        {
            var offer = new JsonObject { ["@type"] = "Offer", ["price"] = l.Price, ["priceCurrency"] = "USD" };
            if (l.Attribution.Office is { } office) offer["offeredBy"] = new JsonObject { ["@type"] = "Organization", ["name"] = office };
            listing["offers"] = offer;
        }
        return listing.ToJsonString();
    }
}
