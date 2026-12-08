using ListingSearch.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Tests;

/// <summary>
/// Known listings for search tests: a tenant (<c>searcher</c> on <c>search.test</c>) subscribed to one source, a second tenant subscribed to another source,
/// and a spread of rows chosen so every filter and sort has something to prove.
/// </summary>
public sealed class SearchFixture
{
    public const string Host = "search.test";
    public const string OtherHost = "other.test";
    public static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>The 60 Houma houses, 100,000 and up, listed one day apart (index 0 is newest).</summary>
    public const int HouseCount = 60;

    public List<Listing> Rows { get; } = [];
    public int SourceId { get; private set; }
    public int OtherSourceId { get; private set; }

    /// <summary>Rows a visitor sees with no filter: the houses, the condo, the lot and the address-withheld house.</summary>
    public IEnumerable<Listing> DefaultVisible => Rows.Where(r => r.SourceId == SourceId && r.StandardStatus == "Active" && !r.Removed && r.InternetEntireListingDisplayYN);

    public static async Task<SearchFixture> CreateAsync(SearchFactory factory, bool sampleSource = false, int maxResults = 500)
    {
        var fixture = new SearchFixture();
        await factory.WithDbAsync(async db =>
        {
            var source = new ListingSource { Code = "fixture", Name = "Fixture MLS", ProviderKind = ListingProviderKind.Sample, IsSample = sampleSource, Enabled = true, MediaMode = MediaMode.RemoteUrl, DisplayableStatuses = "Active,Pending", MaxResultsPerSearch = maxResults, LastSuccessfulSyncUtc = Now };
            var other = new ListingSource { Code = "elsewhere", Name = "Other MLS", ProviderKind = ListingProviderKind.Sample, Enabled = true, MediaMode = MediaMode.RemoteUrl, DisplayableStatuses = "Active", LastSuccessfulSyncUtc = Now };
            db.ListingSources.AddRange(source, other);
            await db.SaveChangesAsync();
            fixture.SourceId = source.Id;
            fixture.OtherSourceId = other.Id;

            var tenant = new Tenant { Key = "searcher", Name = "Searcher Realty", Status = TenantStatus.Active };
            tenant.Domains.Add(new TenantDomain { Host = Host, IsPrimary = true });
            var tenant2 = new Tenant { Key = "elsewhere", Name = "Elsewhere Realty", Status = TenantStatus.Active };
            tenant2.Domains.Add(new TenantDomain { Host = OtherHost, IsPrimary = true });
            db.Tenants.AddRange(tenant, tenant2);
            await db.SaveChangesAsync();
            db.TenantSources.Add(new TenantSource { TenantId = tenant.Id, SourceId = source.Id });
            db.TenantSources.Add(new TenantSource { TenantId = tenant2.Id, SourceId = other.Id });

            for (var i = 0; i < HouseCount; i++)
                fixture.Rows.Add(Row(source.Id, $"FX-{i + 1:D3}", price: 100000 + i * 1000, beds: 3, baths: 2, sqft: 1500 + i * 10, status: "Active", city: "Houma", zip: "70360",
                    street: $"{100 + i} Oak St", daysAgo: i, lot: 0.2m + i * 0.01m, year: 1960 + i));
            fixture.Rows.Add(Row(source.Id, "FX-CONDO", price: 150000, beds: 2, baths: 1, sqft: 900, bucket: "condo", city: "Thibodaux", zip: "70301", street: "7 River Ct", daysAgo: 1.5, lot: 0.05m, year: 2005));
            fixture.Rows.Add(Row(source.Id, "FX-LAND", price: 40000, beds: null, baths: null, sqft: null, bucket: "land", type: "Land", city: "Houma", zip: "70363", street: "Lot 5 Bayou Rd", daysAgo: 2.5, lot: 5m, year: null));
            fixture.Rows.Add(Row(source.Id, "FX-WITHHELD", price: 175000, beds: 4, baths: 3, sqft: 2400, city: "Houma", zip: "70360", street: "999 Secret Ln", daysAgo: 3.5, lot: 0.5m, year: 2010, addressVisible: false));
            fixture.Rows.Add(Row(source.Id, "FX-PENDING", price: 210000, beds: 3, baths: 2, sqft: 1800, status: "Pending", city: "Houma", zip: "70360", street: "55 Pending Pl", daysAgo: 4.5, lot: 0.3m, year: 2001));
            fixture.Rows.Add(Row(source.Id, "FX-SOLD", price: 190000, beds: 3, baths: 2, sqft: 1800, status: "Closed", city: "Houma", zip: "70360", street: "56 Sold Pl", daysAgo: 5.5, lot: 0.3m, year: 2001));
            fixture.Rows.Add(Row(source.Id, "FX-REMOVED", price: 120000, beds: 3, baths: 2, sqft: 1400, city: "Houma", zip: "70360", street: "57 Gone Pl", daysAgo: 6.5, lot: 0.3m, year: 2001, removed: true));
            fixture.Rows.Add(Row(source.Id, "FX-NOWEB", price: 130000, beds: 3, baths: 2, sqft: 1400, city: "Houma", zip: "70360", street: "58 Optout Pl", daysAgo: 7.5, lot: 0.3m, year: 2001, entireListing: false));
            fixture.Rows.Add(Row(other.Id, "OTHER-1", price: 99000, beds: 3, baths: 2, sqft: 1300, city: "Elsewhere", zip: "99999", street: "1 Far Way", daysAgo: 1, lot: 0.2m, year: 1999));

            // One house with everything a detail page can show.
            var seven = fixture.Rows.Single(r => r.ListingId == "FX-007");
            seven.PublicRemarks = "A bright three bedroom home near the bayou. " + new string('x', 30) + " Well kept & ready to move in.";
            seven.StoriesTotal = 2; seven.GarageSpaces = 2; seven.TaxAnnualAmount = 1800; seven.PropertySubType = "Single Family Residence";
            seven.WaterfrontYN = true; seven.PoolPrivateYN = true;
            seven.Details = "{\"Heating\":\"Central\",\"Cooling\":\"Central Air\",\"Roof\":\"Metal\",\"ElementarySchool\":\"Sample Elementary\",\"FloodZone\":\"X\",\"Features\":\"waterfront,pool\"}";
            seven.Media = [
                new ListingMedia { Order = 1, Url = "https://photos.example.test/FX-007-b.jpg", Width = 800, Height = 600 },
                new ListingMedia { Order = 0, Url = "https://photos.example.test/FX-007-a.jpg", Width = 800, Height = 600, Caption = "Front of the house" },
                new ListingMedia { Order = 2, Url = "https://photos.example.test/FX-007-c.jpg", Width = 800, Height = 600 }];
            var real = DateTime.UtcNow;
            seven.OpenHouses = [
                new OpenHouse { OpenHouseKey = "OH-FUTURE", StartUtc = real.AddDays(2).Date.AddHours(17), EndUtc = real.AddDays(2).Date.AddHours(19), Remarks = "Refreshments served" },
                new OpenHouse { OpenHouseKey = "OH-PAST", StartUtc = real.AddDays(-3), EndUtc = real.AddDays(-3).AddHours(2) }];

            db.Listings.AddRange(fixture.Rows);
            await db.SaveChangesAsync();
            return 0;
        });
        return fixture;
    }

    private static Listing Row(int sourceId, string id, decimal price, int? beds, decimal? baths, int? sqft, string status = "Active", string bucket = "house", string type = "Residential",
        string city = "Houma", string zip = "70360", string street = "1 Main St", double daysAgo = 0, decimal lot = 0.2m, int? year = 2000, bool addressVisible = true, bool removed = false, bool entireListing = true)
    {
        var parts = street.Split(' ', 2);
        return new Listing
        {
            SourceId = sourceId, ListingKey = "KEY-" + id, ListingId = id, StandardStatus = status, PropertyType = type, TypeBucket = bucket,
            ListPrice = price, OriginalListPrice = price, OnMarketDate = Now.AddDays(-daysAgo), ModificationTimestamp = Now.AddDays(-daysAgo),
            Latitude = 29.6, Longitude = -90.7, StreetNumber = parts[0], StreetName = parts.Length > 1 ? parts[1] : null, City = city, StateOrProvince = "LA", PostalCode = zip, CountyOrParish = "Terrebonne",
            BedroomsTotal = beds, BathroomsTotalDecimal = baths, LivingArea = sqft, LotSizeAcres = lot, YearBuilt = year,
            InternetAddressDisplayYN = addressVisible, InternetEntireListingDisplayYN = entireListing, Removed = removed,
            AddressSlug = addressVisible ? Web.Common.Slug.Make(parts[0], parts.Length > 1 ? parts[1] : null, null, city, "LA", zip) : "",
            PrimaryPhotoUrl = "https://photos.example.test/" + id + ".jpg", PhotoCount = 1,
            FirstSeenUtc = Now, LastSeenUtc = Now
        };
    }
}
