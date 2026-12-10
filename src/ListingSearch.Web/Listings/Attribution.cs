using ListingSearch.Web.Data;

namespace ListingSearch.Web.Listings;

/// <summary>
/// The listing office, agent and contact a card or detail page must name, already cut down to what the source's rule allows (LS 8).
/// A level that asks for more than the feed delivered shows what exists; a listing with no office shows nothing.
/// <see cref="Contact"/> is the listing participant's phone, else the office phone, else the participant's email (rules that require "email or phone").
/// <see cref="Source"/> names the MLS when the source requires it on every listing.
/// </summary>
public sealed record AttributionModel(string? Office, string? Agent, string? Contact, string? Source = null)
{
    public static readonly AttributionModel None = new(null, null, null);

    public bool IsEmpty => Office is null;

    public static AttributionModel For(AttributionLevel level, string? office, string? agent, string? officePhone, string? agentPhone = null, string? agentEmail = null, string? source = null)
    {
        var o = Clean(office);
        if (level == AttributionLevel.None || o is null) return None;
        return new AttributionModel(
            o,
            level >= AttributionLevel.OfficeAndAgent ? Clean(agent) : null,
            level >= AttributionLevel.OfficeAgentAndPhone ? Clean(agentPhone) ?? Clean(officePhone) ?? Clean(agentEmail) : null,
            Clean(source));
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
