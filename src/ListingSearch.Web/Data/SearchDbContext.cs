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
            e.Property(x => x.LogoAlt).HasMaxLength(200);
            e.Property(x => x.FontPair).HasMaxLength(32);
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
