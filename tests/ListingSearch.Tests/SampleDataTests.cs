using System.Text.RegularExpressions;
using ListingSearch.Web.Listings;

namespace ListingSearch.Tests;

public class SampleDataTests
{
    private static string SampleFolder => Path.Combine(RepoRoot.Path, "src", "ListingSearch.Web", "wwwroot", "sample");

    public static TheoryData<int> Days => new() { 0, 1, 57, 400, 4000 };

    [Theory]
    [MemberData(nameof(Days))]
    public void Every_listing_is_clearly_sample_data_placed_inside_its_community(int day)
    {
        var listings = SampleData.Listings(day).ToList();
        Assert.InRange(listings.Count, 280, 320);
        Assert.Equal(listings.Count, listings.Select(l => l.ListingKey).Distinct().Count());
        Assert.Equal(listings.Count, listings.Select(l => l.ListingId).Distinct().Count());
        foreach (var l in listings)
        {
            Assert.StartsWith("SAMPLE-", l.ListingId);
            Assert.StartsWith("Sample ", l.ListOfficeName);
            Assert.StartsWith("SAMPLE-OFFICE-", l.ListOfficeMlsId);
            var community = SampleData.Communities.Single(c => c.City == l.City && c.PostalCode == l.PostalCode && c.Parish == l.CountyOrParish);
            Assert.InRange(l.Latitude!.Value, community.South, community.North);
            Assert.InRange(l.Longitude!.Value, community.West, community.East);
            Assert.InRange(l.Media.Count, 3, 8);
            Assert.Equal(l.Media.Count, l.Media.Select(m => m.Url).Distinct().Count());
            foreach (var m in l.Media)
            {
                Assert.Matches(@"^/sample/[a-z0-9-]+\.svg$", m.Url);
                Assert.True(File.Exists(Path.Combine(SampleFolder, Path.GetFileName(m.Url))), m.Url);
            }
            Assert.Contains("Sample", l.PublicRemarks);
            Assert.InRange(l.ModificationTimestamp, SampleData.DayStart(day - SampleData.LifetimeDays), SampleData.DayStart(day).AddHours(1));
        }
    }

    [Fact]
    public void The_set_is_a_pure_function_of_the_day_and_about_ten_listings_use_the_first_office()
    {
        Assert.Equal(SampleData.Listings(40).Select(l => (l.ListingKey, l.ListPrice, l.StandardStatus, l.ModificationTimestamp)),
                     SampleData.Listings(40).Select(l => (l.ListingKey, l.ListPrice, l.StandardStatus, l.ModificationTimestamp)));
        foreach (var day in new[] { 0, 30, 400 })
            Assert.InRange(SampleData.Listings(day).Count(l => l.ListOfficeMlsId == SampleData.OfficeOneId), 4, 20);
    }

    [Fact]
    public void Each_day_three_listings_appear_three_leave_and_a_handful_change()
    {
        int priceChanges = 0, statusChanges = 0;
        const int days = 60;
        for (var d = 200; d < 200 + days; d++)
        {
            var before = SampleData.Listings(d - 1).ToDictionary(l => l.ListingKey);
            var after = SampleData.Listings(d).ToDictionary(l => l.ListingKey);
            Assert.Equal(3, after.Keys.Except(before.Keys).Count());
            Assert.Equal(3, before.Keys.Except(after.Keys).Count());
            foreach (var (key, now) in after)
            {
                if (!before.TryGetValue(key, out var was)) continue;
                if (now.ListPrice != was.ListPrice) priceChanges++;
                if (now.StandardStatus != was.StandardStatus) statusChanges++;
                if (now.ListPrice != was.ListPrice || now.StandardStatus != was.StandardStatus)
                    Assert.Equal(SampleData.DayStart(d).Date, now.ModificationTimestamp.Date);
                else
                    Assert.Equal(was.ModificationTimestamp, now.ModificationTimestamp);
            }
        }
        Assert.InRange(priceChanges / (double)days, 2.5, 8);
        Assert.InRange(statusChanges / (double)days, 1.2, 5.5);
    }

    [Fact]
    public void Open_houses_fall_in_the_next_two_weeks_and_belong_to_listings_of_the_day()
    {
        var now = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);
        var keys = SampleData.Listings(SampleData.DayNumber(now)).Select(l => l.ListingKey).ToHashSet();
        var houses = SampleData.OpenHouses(now).ToList();
        Assert.InRange(houses.Count, 10, 120);
        Assert.All(houses, h =>
        {
            Assert.True(h.EndUtc > now);
            Assert.True(h.StartUtc < now.AddDays(14));
            Assert.Contains(h.ListingKey, keys);
        });
        Assert.Equal(houses.Count, houses.Select(h => h.OpenHouseKey).Distinct().Count());
    }

    [Fact]
    public void The_24_photo_files_exist_and_are_small_stamped_and_self_contained()
    {
        var files = Directory.GetFiles(SampleFolder, "*.svg").Select(Path.GetFileNameWithoutExtension).OrderBy(x => x).ToList();
        Assert.Equal(24, files.Count);
        Assert.Equal(SampleData.PhotoNames.OrderBy(x => x), files);
        foreach (var file in Directory.GetFiles(SampleFolder, "*.svg"))
        {
            var text = File.ReadAllText(file);
            Assert.True(new FileInfo(file).Length < 4096, file);
            Assert.Contains("Sample", text);
            Assert.DoesNotContain("<script", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotMatch(@"(?i)\b(href|xlink|src)\s*=|@import|<image|<foreignObject|<use\b|url\(\s*['""]?(?!#)", text);
            Assert.DoesNotMatch(@"https?://(?!www\.w3\.org/2000/svg)", text);
            Assert.Contains("viewBox=\"0 0 800 600\"", text);
        }
        Assert.Equal(6, files.Select(f => Regex.Replace(f!, "-[a-d]$", "")).Distinct().Count());
    }
}
