using ListingSearch.Web.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Tests;

/// <summary>A throwaway, migrated LocalDB database for tests that do not need the web host.</summary>
public sealed class TestDb : IDbContextFactory<SearchDbContext>, IDisposable
{
    public string Name { get; } = "ListingSearch_t_" + Guid.NewGuid().ToString("N");
    private readonly DbContextOptions<SearchDbContext> _options;

    public TestDb()
    {
        _options = new DbContextOptionsBuilder<SearchDbContext>().UseSqlServer(ConnectionStringFor(Name)).Options;
        using var db = new SearchDbContext(_options);
        db.Database.Migrate();
    }

    public static string ConnectionStringFor(string name) =>
        $"Server=(localdb)\\MSSQLLocalDB;Database={name};Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=true";

    public SearchDbContext CreateDbContext() => new(_options) { Scope = TenantScope.Everything };

    public static void Drop(string name)
    {
        try
        {
            using var connection = new SqlConnection("Server=(localdb)\\MSSQLLocalDB;Database=master;Trusted_Connection=True;TrustServerCertificate=True");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"IF DB_ID(N'{name}') IS NOT NULL BEGIN ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]; END";
            command.ExecuteNonQuery();
        }
        catch (SqlException)
        {
            // Best effort: a leftover throwaway database is harmless.
        }
    }

    public void Dispose()
    {
        SqlConnection.ClearAllPools();
        Drop(Name);
    }
}
