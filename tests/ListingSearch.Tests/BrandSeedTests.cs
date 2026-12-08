using ListingSearch.Web.Common;
using ListingSearch.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace ListingSearch.Tests;

public class BrandSeedTests : IDisposable
{
    private readonly TestDb _db = new();
    private readonly string _mediaPath = Path.Combine(Path.GetTempPath(), "ls-media-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        _db.Dispose();
        if (Directory.Exists(_mediaPath)) Directory.Delete(_mediaPath, true);
    }

    private Seeder Seeder(bool demo = false)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Media:Path"] = _mediaPath, ["Seed:DemoTenant"] = demo ? "true" : "false" }).Build();
        var env = new TestEnvironment();
        return new Seeder(_db, config, TimeProvider.System, new MediaStore(config, env, _db), env, NullLogger<Seeder>.Instance);
    }

    [Fact]
    public async Task The_brand_set_applies_once_and_creates_one_logo_row_and_file()
    {
        await Seeder().RunAsync();
        await Seeder().RunAsync();
        await using var db = _db.CreateDbContext();
        var tenant = await db.Tenants.Include(t => t.LogoMedia).SingleAsync(t => t.Key == "beautifulday");
        Assert.Equal("#F8F5EF", tenant.BrandBackground);
        Assert.NotNull(tenant.LogoMedia);
        Assert.Equal(1, await db.MediaFiles.CountAsync());
        Assert.Single(Directory.GetFiles(_mediaPath));
        Assert.True(File.Exists(Path.Combine(_mediaPath, tenant.LogoMedia!.FileName)));
    }

    [Fact]
    public async Task A_changed_brand_value_survives_a_further_run()
    {
        await Seeder().RunAsync();
        await using (var db = _db.CreateDbContext())
        {
            (await db.Tenants.SingleAsync(t => t.Key == "beautifulday")).BrandPrimary = "#123456";
            await db.SaveChangesAsync();
        }
        await Seeder().RunAsync();
        await using var check = _db.CreateDbContext();
        Assert.Equal("#123456", (await check.Tenants.SingleAsync(t => t.Key == "beautifulday")).BrandPrimary);
    }

    [Fact]
    public async Task A_removed_logo_is_not_restored_by_a_further_run()
    {
        await Seeder().RunAsync();
        await using (var db = _db.CreateDbContext())
        {
            (await db.Tenants.SingleAsync(t => t.Key == "beautifulday")).LogoMediaId = null;
            await db.SaveChangesAsync();
        }
        await Seeder().RunAsync();
        await using var check = _db.CreateDbContext();
        Assert.Null((await check.Tenants.SingleAsync(t => t.Key == "beautifulday")).LogoMediaId);
        Assert.Equal(1, await check.MediaFiles.CountAsync());
    }

    [Fact]
    public async Task The_demo_brand_set_exists_only_with_the_demo_tenant()
    {
        await Seeder(demo: false).RunAsync();
        await using (var db = _db.CreateDbContext())
        {
            Assert.False(await db.SeedSets.AnyAsync(s => s.Name == "demo-brand-1"));
            Assert.True(await db.SeedSets.AnyAsync(s => s.Name == "beautifulday-brand-1"));
        }
        await Seeder(demo: true).RunAsync();
        await using var check = _db.CreateDbContext();
        Assert.True(await check.SeedSets.AnyAsync(s => s.Name == "demo-brand-1"));
        Assert.Equal("#0B5CAD", (await check.Tenants.SingleAsync(t => t.Key == "demo")).BrandPrimary);
    }

    [Fact]
    public async Task The_media_store_serves_only_names_it_generated_and_never_a_path_outside_its_folder()
    {
        await Seeder().RunAsync();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Media:Path"] = _mediaPath }).Build();
        var store = new MediaStore(config, new TestEnvironment(), _db);
        await using var db = _db.CreateDbContext();
        var name = (await db.MediaFiles.SingleAsync()).FileName;
        var found = await store.OpenAsync(name);
        Assert.NotNull(found);
        await found!.Value.Stream.DisposeAsync();
        foreach (var bad in new[] { "../" + name, "..\\" + name, name + "/", "/" + name, name.ToUpperInvariant(), "x" + name, Path.Combine(_mediaPath, name), "" })
            Assert.Null(await store.OpenAsync(bad));
    }
}
