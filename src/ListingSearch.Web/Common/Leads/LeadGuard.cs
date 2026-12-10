namespace ListingSearch.Web.Common.Leads;

// Origin: BeautifulDayRealty src/BeautifulDay.Web/Common/LeadGuard.cs (S6 section 5.2), copied once and owned here.

public enum GuardVerdict { Accept, Spam, Expired }

/// <summary>The spam and timing rules for an inquiry post. Pure.</summary>
public static class LeadGuard
{
    public static readonly TimeSpan MinimumFillTime = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan MaximumAge = TimeSpan.FromHours(2);

    /// <summary>First match wins: unreadable token or one issued for another tenant or listing, filled honeypot, too fast (spam); too old (expired); otherwise accept.</summary>
    public static (GuardVerdict Verdict, string Reason) Check(
        bool tokenValid, int tokenTenantId, string tokenListingId, int tenantId, string listingId, DateTime renderedUtc, DateTime nowUtc, string honeypot)
    {
        if (!tokenValid || tokenTenantId != tenantId || !string.Equals(tokenListingId, listingId, StringComparison.Ordinal)) return (GuardVerdict.Spam, "token");
        if (!string.IsNullOrWhiteSpace(honeypot)) return (GuardVerdict.Spam, "honeypot");
        var age = nowUtc - renderedUtc;
        if (age < MinimumFillTime) return (GuardVerdict.Spam, "fast");
        if (age > MaximumAge) return (GuardVerdict.Expired, "");
        return (GuardVerdict.Accept, "");
    }
}
