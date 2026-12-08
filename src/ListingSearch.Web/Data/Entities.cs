namespace ListingSearch.Web.Data;

public enum TenantStatus { Draft, Active, Suspended, Closed }

/// <summary>One brokerage = one search site (LS 2.1). Branding columns arrive in B1.</summary>
public class Tenant
{
    public int Id { get; set; }
    /// <summary>Unique, lowercase, used in ?account=.</summary>
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public TenantStatus Status { get; set; } = TenantStatus.Draft;
    /// <summary>Comma list; empty = any https site.</summary>
    public string ReturnHosts { get; set; } = "";
    public string? ParentSiteUrl { get; set; }
    public string? ParentSiteName { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Street { get; set; }
    public string? City { get; set; }
    public string? State { get; set; }
    public string? Postal { get; set; }
    public string? LicenseText { get; set; }
    public List<TenantDomain> Domains { get; set; } = [];
}

public class TenantDomain
{
    public int Id { get; set; }
    public int TenantId { get; set; }
    public Tenant Tenant { get; set; } = null!;
    /// <summary>Unique, lowercase host name.</summary>
    public string Host { get; set; } = "";
    public bool IsPrimary { get; set; }
}

/// <summary>Marks a seed set as applied so rows an administrator may delete never come back (LS 2.4).</summary>
public class SeedSet
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public DateTime AppliedUtc { get; set; }
}
