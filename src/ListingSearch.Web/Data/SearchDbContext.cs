using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Web.Data;

/// <summary>
/// The tenant a context may see (LS 2.3). A new context sees no tenant-owned row until a scope is chosen:
/// <see cref="TenantScope.ForTenant"/> for tenant work, <see cref="TenantScope.Everything"/> for platform work (host resolution, seeding, sync).
/// </summary>
public sealed record TenantScope(int? TenantId, bool All)
{
    public static readonly TenantScope None = new(null, false);
    public static readonly TenantScope Everything = new(null, true);
    public static TenantScope ForTenant(int tenantId) => new(tenantId, false);
}

public class SearchDbContext(DbContextOptions<SearchDbContext> options) : DbContext(options)
{
    /// <summary>Read by the global query filters of tenant-owned tables; per context instance.</summary>
    public TenantScope Scope { get; set; } = TenantScope.None;

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<TenantDomain> TenantDomains => Set<TenantDomain>();
    public DbSet<SeedSet> SeedSets => Set<SeedSet>();
    public DbSet<Media> MediaFiles => Set<Media>();
    public DbSet<ListingSource> ListingSources => Set<ListingSource>();
    public DbSet<TenantSource> TenantSources => Set<TenantSource>();
    public DbSet<Listing> Listings => Set<Listing>();
    public DbSet<ListingMedia> ListingMedia => Set<ListingMedia>();
    public DbSet<OpenHouse> OpenHouses => Set<OpenHouse>();
    public DbSet<SyncRun> SyncRuns => Set<SyncRun>();
    public DbSet<Lead> Leads => Set<Lead>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Tenant>(e =>
        {
            e.Property(x => x.Key).HasMaxLength(64).IsRequired();
            e.HasIndex(x => x.Key).IsUnique();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.ReturnHosts).HasMaxLength(1000);
            e.Property(x => x.ParentSiteUrl).HasMaxLength(500);
            e.Property(x => x.ParentSiteName).HasMaxLength(200);
            e.Property(x => x.Phone).HasMaxLength(40);
            e.Property(x => x.Email).HasMaxLength(200);
            e.Property(x => x.Street).HasMaxLength(200);
            e.Property(x => x.City).HasMaxLength(100);
            e.Property(x => x.State).HasMaxLength(50);
            e.Property(x => x.Postal).HasMaxLength(20);
            e.Property(x => x.LicenseText).HasMaxLength(1000);
            e.Property(x => x.ExtraDisclaimer).HasMaxLength(2000);
            e.Property(x => x.OfficeMlsIds).HasMaxLength(400);
            e.Property(x => x.LogoAlt).HasMaxLength(200);
            e.Property(x => x.FontPair).HasMaxLength(32);
            e.Property(x => x.ThemeKey).HasMaxLength(50);
            e.Property(x => x.BrandBackground).HasMaxLength(7);
            e.Property(x => x.BrandText).HasMaxLength(7);
            e.Property(x => x.BrandPrimary).HasMaxLength(7);
            e.Property(x => x.BrandHeader).HasMaxLength(7);
            e.Property(x => x.BrandFooter).HasMaxLength(7);
            e.Property(x => x.BrandSurfaceAlt).HasMaxLength(7);
            e.Property(x => x.BrandHeading).HasMaxLength(7);
            e.Property(x => x.BrandMuted).HasMaxLength(7);
            e.Property(x => x.BrandBorder).HasMaxLength(7);
            e.HasOne(x => x.LogoMedia).WithMany().HasForeignKey(x => x.LogoMediaId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<TenantDomain>(e =>
        {
            e.Property(x => x.Host).HasMaxLength(255).IsRequired();
            e.HasIndex(x => x.Host).IsUnique();
            // Exactly one primary domain per tenant.
            e.HasIndex(x => x.TenantId).IsUnique().HasFilter("[IsPrimary] = 1").HasDatabaseName("IX_TenantDomains_OnePrimary");
            e.HasOne(x => x.Tenant).WithMany(t => t.Domains).HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => Scope.All || x.TenantId == Scope.TenantId);
        });

        b.Entity<Media>(e =>
        {
            e.ToTable("Media");
            e.Property(x => x.FileName).HasMaxLength(64).IsRequired();
            e.HasIndex(x => x.FileName).IsUnique();
            e.Property(x => x.ContentType).HasMaxLength(64).IsRequired();
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ListingSource>(e =>
        {
            e.Property(x => x.Code).HasMaxLength(64).IsRequired();
            e.HasIndex(x => x.Code).IsUnique();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.ProviderKind).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.MediaMode).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.LastError).HasMaxLength(1000);
            e.Property(x => x.CountyOrParishFilter).HasMaxLength(2000);
            e.Property(x => x.SyncedCountyOrParishFilter).HasMaxLength(2000);
            e.Property(x => x.DisplayableStatuses).HasMaxLength(200).IsRequired();
            e.Property(x => x.MlsDisplayName).HasMaxLength(200);
            e.Property(x => x.DisclaimerText).HasMaxLength(3000);
            e.Property(x => x.CopyrightText).HasMaxLength(500);
            e.Property(x => x.ShowListingIdLabel).HasMaxLength(40);
            e.Property(x => x.AttributionOnResults).HasConversion<string>().HasMaxLength(24);
            e.Property(x => x.AttributionOnDetail).HasConversion<string>().HasMaxLength(24);
            e.HasOne(x => x.MlsLogoMedia).WithMany().HasForeignKey(x => x.MlsLogoMediaId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<TenantSource>(e =>
        {
            e.HasKey(x => new { x.TenantId, x.SourceId });
            e.HasOne(x => x.Tenant).WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Source).WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => Scope.All || x.TenantId == Scope.TenantId);
        });

        b.Entity<Listing>(e =>
        {
            e.HasOne(x => x.Source).WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.ListingKey).HasMaxLength(64).IsRequired();
            e.Property(x => x.ListingId).HasMaxLength(40).IsRequired();
            e.Property(x => x.StandardStatus).HasMaxLength(24).IsRequired();
            e.Property(x => x.PropertyType).HasMaxLength(60);
            e.Property(x => x.PropertySubType).HasMaxLength(60);
            foreach (var price in new[] { "ListPrice", "OriginalListPrice", "ClosePrice", "TaxAnnualAmount", "AssociationFee" }) e.Property(price).HasPrecision(14, 2);
            e.Property(x => x.StreetNumber).HasMaxLength(30);
            e.Property(x => x.StreetName).HasMaxLength(120);
            e.Property(x => x.UnitNumber).HasMaxLength(30);
            e.Property(x => x.UnparsedAddress).HasMaxLength(300);
            e.Property(x => x.City).HasMaxLength(100);
            e.Property(x => x.StateOrProvince).HasMaxLength(30);
            e.Property(x => x.PostalCode).HasMaxLength(12);
            e.Property(x => x.CountyOrParish).HasMaxLength(80);
            e.Property(x => x.SubdivisionName).HasMaxLength(120);
            e.Property(x => x.BathroomsTotalDecimal).HasPrecision(5, 1);
            e.Property(x => x.LotSizeAcres).HasPrecision(12, 4);
            e.Property(x => x.Directions).HasMaxLength(2000);
            e.Property(x => x.ListOfficeName).HasMaxLength(160);
            e.Property(x => x.ListOfficeMlsId).HasMaxLength(60);
            e.Property(x => x.ListOfficePhone).HasMaxLength(40);
            e.Property(x => x.ListAgentFullName).HasMaxLength(160);
            e.Property(x => x.ListAgentMlsId).HasMaxLength(60);
            e.Property(x => x.ListAgentEmail).HasMaxLength(200);
            e.Property(x => x.ListAgentPreferredPhone).HasMaxLength(40);
            e.Property(x => x.CoListOfficeName).HasMaxLength(160);
            e.Property(x => x.CoListAgentFullName).HasMaxLength(160);
            e.Property(x => x.BuyerOfficeName).HasMaxLength(160);
            e.Property(x => x.VirtualTourURLUnbranded).HasMaxLength(500);
            e.Property(x => x.AssociationFeeFrequency).HasMaxLength(30);
            e.Property(x => x.LeaseAmountFrequency).HasMaxLength(40);
            e.Property(x => x.PrimaryPhotoUrl).HasMaxLength(500);
            e.Property(x => x.TypeBucket).HasMaxLength(16).IsRequired();
            e.Property(x => x.AddressSlug).HasMaxLength(200).IsRequired();
            e.HasIndex(x => new { x.SourceId, x.ListingKey }).IsUnique();
            e.HasIndex(x => new { x.SourceId, x.ListingId });
            e.HasIndex(x => new { x.SourceId, x.StandardStatus, x.ListPrice });
            e.HasIndex(x => new { x.SourceId, x.City });
            e.HasIndex(x => new { x.SourceId, x.PostalCode });
            e.HasIndex(x => new { x.Latitude, x.Longitude });
            e.HasIndex(x => x.ModificationTimestamp);
        });

        b.Entity<ListingMedia>(e =>
        {
            e.ToTable("ListingMedia");
            e.HasOne(x => x.Listing).WithMany(l => l.Media).HasForeignKey(x => x.ListingId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Url).HasMaxLength(500).IsRequired();
            e.Property(x => x.Caption).HasMaxLength(300);
            e.HasIndex(x => new { x.ListingId, x.Order });
        });

        b.Entity<OpenHouse>(e =>
        {
            e.HasOne(x => x.Listing).WithMany(l => l.OpenHouses).HasForeignKey(x => x.ListingId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.OpenHouseKey).HasMaxLength(80).IsRequired();
            e.Property(x => x.Remarks).HasMaxLength(500);
            e.HasIndex(x => new { x.ListingId, x.OpenHouseKey }).IsUnique();
            e.HasIndex(x => x.EndUtc);
        });

        b.Entity<SyncRun>(e =>
        {
            e.HasOne(x => x.Source).WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Outcome).HasMaxLength(16).IsRequired();
            e.Property(x => x.Error).HasMaxLength(1000);
            e.HasIndex(x => new { x.SourceId, x.StartedUtc });
        });

        b.Entity<Lead>(e =>
        {
            e.HasOne(x => x.Tenant).WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => Scope.All || x.TenantId == Scope.TenantId);
            e.HasIndex(x => x.SubmissionId).IsUnique();
            e.Property(x => x.Status).HasMaxLength(8).IsRequired();
            e.Property(x => x.SpamReason).HasMaxLength(20).IsRequired();
            e.Property(x => x.Request).HasMaxLength(12).IsRequired();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Email).HasMaxLength(200).IsRequired();
            e.Property(x => x.Phone).HasMaxLength(50).IsRequired();
            e.Property(x => x.PreferredTime).HasMaxLength(200).IsRequired();
            e.Property(x => x.Message).IsRequired();
            e.Property(x => x.ConsentText).HasMaxLength(1000).IsRequired();
            e.Property(x => x.ListingId).HasMaxLength(40).IsRequired();
            e.Property(x => x.ListingAddress).HasMaxLength(300).IsRequired();
            e.Property(x => x.ListingPrice).HasMaxLength(40).IsRequired();
            e.Property(x => x.ListingStatus).HasMaxLength(24).IsRequired();
            e.Property(x => x.ListingUrl).HasMaxLength(500).IsRequired();
            e.Property(x => x.SourceCode).HasMaxLength(64).IsRequired();
            e.Property(x => x.LastError).HasMaxLength(500).IsRequired();
            e.Property(x => x.RemoteId).HasMaxLength(40).IsRequired();
            e.HasIndex(x => new { x.DeliveredUtc, x.FailedUtc, x.NextAttemptUtc });
        });

        b.Entity<SeedSet>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(64).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
        });
    }
}

public static class SearchDbContextFactoryExtensions
{
    /// <summary>A context that sees every tenant's rows: host resolution, seeding, sync and platform admin only.</summary>
    public static async Task<SearchDbContext> CreateUnscopedAsync(this IDbContextFactory<SearchDbContext> factory, CancellationToken ct = default)
    {
        var db = await factory.CreateDbContextAsync(ct);
        db.Scope = TenantScope.Everything;
        return db;
    }

    /// <summary>A context limited to one tenant's rows.</summary>
    public static async Task<SearchDbContext> CreateForTenantAsync(this IDbContextFactory<SearchDbContext> factory, int tenantId, CancellationToken ct = default)
    {
        var db = await factory.CreateDbContextAsync(ct);
        db.Scope = TenantScope.ForTenant(tenantId);
        return db;
    }
}
