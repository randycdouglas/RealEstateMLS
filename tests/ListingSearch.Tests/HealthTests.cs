using System.Net;

namespace ListingSearch.Tests;

public class HealthTests : IDisposable
{
    private readonly SearchFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Healthz_is_200_with_the_database_up_and_503_when_it_cannot_connect()
    {
        var client = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz")).StatusCode);

        Microsoft.Data.SqlClient.SqlConnection.ClearAllPools();
        TestDb.Drop(_factory.DatabaseName);

        var down = await client.GetAsync("/healthz");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, down.StatusCode);
    }
}
