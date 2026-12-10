using System.Globalization;
using Microsoft.AspNetCore.DataProtection;

namespace ListingSearch.Web.Common.Leads;

// Origin: BeautifulDayRealty src/BeautifulDay.Web/Common/LeadFormToken.cs (S6 section 5.1), copied once and owned here. The token names the tenant and the
// listing instead of a form slug.

/// <summary>
/// The signed token written into every rendered inquiry form: tenant, listing, when it was rendered and the submission id.
/// Protected with the persisted data-protection keys, so it survives a restart and a redeploy.
/// </summary>
public sealed class LeadFormToken(IDataProtectionProvider provider)
{
    private readonly IDataProtector protector = provider.CreateProtector("ListingSearch.InquiryForm.v1");

    public string Create(int tenantId, string listingId, DateTime renderedUtc, Guid? submissionId = null) =>
        protector.Protect($"{tenantId.ToString(CultureInfo.InvariantCulture)}|{listingId.Replace('|', ' ')}|{renderedUtc.Ticks.ToString(CultureInfo.InvariantCulture)}|{(submissionId ?? Guid.NewGuid()):N}");

    public bool TryRead(string? token, out int tenantId, out string listingId, out DateTime renderedUtc, out Guid submissionId)
    {
        tenantId = 0; listingId = ""; renderedUtc = default; submissionId = default;
        if (string.IsNullOrWhiteSpace(token) || token.Length > 1000) return false;
        try
        {
            var parts = protector.Unprotect(token.Trim()).Split('|');
            if (parts.Length != 4
                || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var tenant)
                || !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                || ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks
                || !Guid.TryParseExact(parts[3], "N", out var id)) return false;
            tenantId = tenant; listingId = parts[1]; renderedUtc = new DateTime(ticks, DateTimeKind.Utc); submissionId = id;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
