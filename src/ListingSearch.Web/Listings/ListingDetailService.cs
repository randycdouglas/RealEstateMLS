using System.Text.Json;
using System.Text.RegularExpressions;
using ListingSearch.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Web.Listings;

public sealed record PhotoModel(string Url, string Alt, int? Width, int? Height);

public sealed record OpenHouseModel(DateTime StartUtc, DateTime EndUtc, string? Remarks);

public sealed record DetailItem(string Label, string Value);

public sealed record DetailSection(string Title, IReadOnlyList<DetailItem> Items);

/// <summary>Everything the detail page shows. A withheld address is already removed here: no street, slug, coordinates or directions.</summary>
public sealed record ListingDetailModel(
    string ListingId, string Slug, decimal Price, string Status, bool AddressWithheld, string? Street, string? CityLine, string? City,
    int? Beds, decimal? Baths, int? Sqft, decimal? LotAcres, int? YearBuilt,
    IReadOnlyList<string> Tags, string? Remarks, double? Latitude, double? Longitude,
    IReadOnlyList<PhotoModel> Photos, IReadOnlyList<OpenHouseModel> OpenHouses, IReadOnlyList<DetailSection> Sections,
    AttributionModel Attribution, string IdLabel, bool IsRental = false, string PriceText = "", bool IsOwnListing = false, string SourceCode = "", DateTime? OnMarketDate = null);

/// <summary>Detail lookups (LS 7.1): by MLS number, within the current tenant's sources only, through the same visibility filter as results.</summary>
public sealed class ListingDetailService(IDbContextFactory<SearchDbContext> factory, TenantSources sources, TimeProvider time, Tenancy.TenantAccessor accessor)
{
    public async Task<ListingDetailModel?> GetAsync(string listingId, CancellationToken ct = default)
    {
        var tenantSources = await sources.GetDisplayableAsync(ct);
        if (string.IsNullOrWhiteSpace(listingId) || listingId.Length > 100 || !await sources.IsReadyAsync(ct)) return null;
        var now = time.GetUtcNow().UtcDateTime;
        var id = listingId.Trim();

        await using var db = await factory.CreateDbContextAsync(ct);
        var l = await ListingVisibility.Visible(db.Listings.AsNoTracking(), tenantSources, s => s.DisplayableStatuses)
            .Where(x => x.ListingId == id)
            .OrderBy(x => x.Id)
            .Include(x => x.Media.OrderBy(m => m.Order))
            .Include(x => x.OpenHouses.Where(o => o.EndUtc > now).OrderBy(o => o.StartUtc))
            .FirstOrDefaultAsync(ct);
        return l is null ? null : Build(l, tenantSources.First(s => s.Id == l.SourceId), accessor.Current?.Tenant?.OfficeMlsIds ?? []);
    }

    /// <summary>
    /// True when the listing exists in one of the tenant's own sources but may not be shown (sold and past the window, removed from the feed, withheld by the seller):
    /// the page answers 410 "no longer available" instead of 404 (L16 4.6). Another tenant's listing, or a number nobody has, is not known here.
    /// </summary>
    public async Task<bool> WasKnownAsync(string listingId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(listingId) || listingId.Length > 100) return false;
        var id = listingId.Trim();
        var sourceIds = (await sources.GetAsync(ct)).Select(s => s.Id).ToList();
        if (sourceIds.Count == 0) return false;
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Listings.AsNoTracking().AnyAsync(l => sourceIds.Contains(l.SourceId) && l.ListingId == id, ct);
    }

    /// <summary>The listing a typed MLS number names, for the search box shortcut. Null when it names nothing the tenant may show.</summary>
    public async Task<(string ListingId, string Slug)?> FindByMlsNumberAsync(string? text, CancellationToken ct = default)
    {
        var tenantSources = await sources.GetDisplayableAsync(ct);
        var id = text?.Trim();
        if (string.IsNullOrEmpty(id) || id.Length > 100 || !await sources.IsReadyAsync(ct)) return null;
        await using var db = await factory.CreateDbContextAsync(ct);
        var hit = await ListingVisibility.Visible(db.Listings.AsNoTracking(), tenantSources, s => s.DisplayableStatuses)
            .Where(x => x.ListingId == id)
            .OrderBy(x => x.Id)
            .Select(x => new { x.ListingId, x.AddressSlug, x.InternetAddressDisplayYN })
            .FirstOrDefaultAsync(ct);
        return hit is null ? null : (hit.ListingId, hit.InternetAddressDisplayYN ? hit.AddressSlug : "");
    }

    private static ListingDetailModel Build(Listing l, SourceView source, IReadOnlyList<string> ownOfficeIds)
    {
        var withheld = !l.InternetAddressDisplayYN;
        var street = withheld ? null : ListingText.Street(l.StreetNumber, l.StreetName, l.UnitNumber, l.UnparsedAddress);
        var cityLine = ListingText.CityLine(l.City, l.StateOrProvince, l.PostalCode);
        var label = street ?? (withheld ? "Address withheld" : "Listing " + l.ListingId);

        var photos = l.Media.OrderBy(m => m.Order).Select((m, i) => new PhotoModel(
            m.Url, string.IsNullOrWhiteSpace(m.Caption) ? $"{label}, photo {i + 1} of {l.Media.Count}" : m.Caption.Trim(), m.Width, m.Height)).ToList();

        var tags = new List<string>();
        if (l.WaterfrontYN) tags.Add("Waterfront");
        if (l.PoolPrivateYN) tags.Add("Private pool");
        if (l.NewConstructionYN) tags.Add("New construction");

        return new ListingDetailModel(
            l.ListingId, withheld ? "" : l.AddressSlug, l.StandardStatus == "Closed" && l.ClosePrice is { } sold ? sold : l.ListPrice, l.StandardStatus,
            withheld, street, cityLine, l.City, l.BedroomsTotal, l.BathroomsTotalDecimal, l.LivingArea, l.LotSizeAcres, l.YearBuilt,
            tags, string.IsNullOrWhiteSpace(l.PublicRemarks) ? null : l.PublicRemarks.Trim(),
            withheld ? null : l.Latitude, withheld ? null : l.Longitude,
            photos, l.OpenHouses.Select(o => new OpenHouseModel(o.StartUtc, o.EndUtc, o.Remarks)).ToList(), Sections(l),
            AttributionModel.For(source.AttributionOnDetail, l.ListOfficeName, l.ListAgentFullName, l.ListOfficePhone, l.ListAgentPreferredPhone, l.ListAgentEmail, source.ShowSource ? source.MlsName : null), source.ListingIdLabel, l.TypeBucket == "rental",
            ListingText.DisplayPrice(l.StandardStatus == "Closed" && l.ClosePrice is { } closed ? closed : l.ListPrice, l.TypeBucket == "rental", l.PropertyType, l.LeaseAmountFrequency),
            !string.IsNullOrWhiteSpace(l.ListOfficeMlsId) && ownOfficeIds.Contains(l.ListOfficeMlsId.Trim(), StringComparer.OrdinalIgnoreCase), source.Code, l.OnMarketDate);
    }

    private static readonly Regex Camel = new(@"(?<=[a-z0-9])(?=[A-Z])", RegexOptions.Compiled);

    /// <summary>Property facts from columns, then the JSON bag grouped into sections by key.</summary>
    private static List<DetailSection> Sections(Listing l)
    {
        var sections = new List<DetailSection>();
        var facts = new List<DetailItem>();
        void Fact(string label, string? value) { if (!string.IsNullOrWhiteSpace(value)) facts.Add(new DetailItem(label, value)); }
        Fact("MLS number", l.ListingId);
        Fact("Property type", l.PropertySubType ?? l.PropertyType);
        Fact("Year built", l.YearBuilt?.ToString());
        Fact("Stories", l.StoriesTotal?.ToString());
        Fact("Garage spaces", l.GarageSpaces?.ToString());
        Fact("Lot size", l.LotSizeAcres is { } acres ? ListingText.Acres(acres) + " acres" : null);
        Fact("Subdivision", l.SubdivisionName);
        Fact("County or parish", l.CountyOrParish);
        Fact("Annual taxes", l.TaxAnnualAmount is { } tax ? ListingText.Price(tax) : null);
        Fact("Association fee", l.AssociationFee is { } fee ? ListingText.Price(fee) + (string.IsNullOrWhiteSpace(l.AssociationFeeFrequency) ? "" : " " + l.AssociationFeeFrequency!.ToLowerInvariant()) : null);
        Fact("On the market since", l.OnMarketDate?.ToString("MMM d, yyyy", System.Globalization.CultureInfo.GetCultureInfo("en-US")));
        sections.Add(new DetailSection("Property facts", facts));

        if (string.IsNullOrWhiteSpace(l.Details)) return sections;
        Dictionary<string, string?>? bag;
        try { bag = JsonSerializer.Deserialize<Dictionary<string, string?>>(l.Details); }
        catch (JsonException) { return sections; }
        if (bag is null) return sections;

        var grouped = new SortedDictionary<int, (string Title, List<DetailItem> Items)>();
        foreach (var (key, value) in bag)
        {
            if (string.IsNullOrWhiteSpace(value) || key == "Features") continue;   // Features duplicates the tags above
            var (order, title) = key switch
            {
                "Heating" or "Cooling" or "Flooring" or "Appliances" or "Fireplace" => (1, "Interior"),
                "Roof" or "Construction" or "Foundation" or "Fencing" => (2, "Exterior and construction"),
                _ when key.Contains("School", StringComparison.Ordinal) => (3, "Schools"),
                "FloodZone" => (4, "Land and flood"),
                _ => (5, "More details")
            };
            if (!grouped.TryGetValue(order, out var group)) grouped[order] = group = (title, []);
            var text = Camel.Replace(key, " ").ToLowerInvariant();
            var label = char.ToUpperInvariant(text[0]) + text[1..];
            label = System.Text.RegularExpressions.Regex.Replace(label, @"\b(mls|hoa|id|idx|sq|ft)\b", m => m.Value is "sq" or "ft" ? m.Value : m.Value.ToUpperInvariant(), System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            group.Items.Add(new DetailItem(label, value.Trim()));
        }
        sections.AddRange(grouped.Values.Select(g => new DetailSection(g.Title, g.Items)));
        return sections;
    }
}
