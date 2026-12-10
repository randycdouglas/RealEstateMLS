namespace ListingSearch.Web.Data;

public enum TenantStatus { Draft, Active, Suspended, Closed }

/// <summary>One brokerage = one search site (LS 2.1). Branding is B1.</summary>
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
    /// <summary>Appended after each source disclaimer in the compliance footer (LS 8).</summary>
    public string? ExtraDisclaimer { get; set; }
    /// <summary>Comma list (up to 5) of MLS office IDs that mark the tenant's own listings for <c>ours=1</c> (L10-R). Null or blank = none recorded.</summary>
    public string? OfficeMlsIds { get; set; }

    // Branding (B1, LS section 9). Colours are #RRGGBB; the four optional ones fall back to derived values.
    public int? LogoMediaId { get; set; }
    public Media? LogoMedia { get; set; }
    public string? LogoAlt { get; set; }
    public string? FontPair { get; set; }
    /// <summary>The look the brokerage chose on its own site (appearance sync): null, classic or an unknown key means the Brand* columns; a known preset overrides them at resolve time.</summary>
    public string? ThemeKey { get; set; }
    public string? BrandBackground { get; set; }
    public string? BrandText { get; set; }
    public string? BrandPrimary { get; set; }
    public string? BrandHeader { get; set; }
    public string? BrandFooter { get; set; }
    public string? BrandSurfaceAlt { get; set; }
    public string? BrandHeading { get; set; }
    public string? BrandMuted { get; set; }
    public string? BrandBorder { get; set; }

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

/// <summary>A stored image (B1: seeded tenant logos; uploads arrive with L11). The file lives under <c>Media:Path</c> under a random name.</summary>
public class Media
{
    public int Id { get; set; }
    /// <summary>Unique, random, like <c>3f9c…e1.webp</c>.</summary>
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    /// <summary>Size of the file in bytes.</summary>
    public long Bytes { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>Null = platform-owned.</summary>
    public int? TenantId { get; set; }
    public DateTime CreatedUtc { get; set; }
}
