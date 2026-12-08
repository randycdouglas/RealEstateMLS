using System.Runtime.CompilerServices;
using ListingSearch.Web.Data;

namespace ListingSearch.Web.Listings;

/// <summary>Serves <see cref="SampleData"/> through the same provider interface a real feed uses (LS 5.4). No requests are made, so every batch reports 0.</summary>
public sealed class SampleListingProvider(TimeProvider time) : IListingProvider
{
    private const int PageSize = 100;

    public ListingProviderKind Kind => ListingProviderKind.Sample;

    public async IAsyncEnumerable<ListingBatch> FetchChangedAsync(ListingSourceInfo source, DateTime? modifiedFromUtc, DateTime modifiedToUtc, [EnumeratorCancellation] CancellationToken ct)
    {
        var statuses = new HashSet<string>(source.DisplayableStatuses, StringComparer.OrdinalIgnoreCase);
        var matching = SampleData.Listings(SampleData.DayNumber(modifiedToUtc))
            .Where(l => statuses.Contains(l.StandardStatus))
            .Where(l => l.ModificationTimestamp <= modifiedToUtc && (modifiedFromUtc is null || l.ModificationTimestamp >= modifiedFromUtc))
            .ToList();
        foreach (var page in matching.Chunk(PageSize))
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return new ListingBatch(page, 0);
        }
    }

    public async IAsyncEnumerable<string> FetchCurrentKeysAsync(ListingSourceInfo source, [EnumeratorCancellation] CancellationToken ct)
    {
        var statuses = new HashSet<string>(source.DisplayableStatuses, StringComparer.OrdinalIgnoreCase);
        foreach (var listing in SampleData.Listings(SampleData.DayNumber(time.GetUtcNow().UtcDateTime)).Where(l => statuses.Contains(l.StandardStatus)))
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return listing.ListingKey;
        }
    }

    public async IAsyncEnumerable<OpenHouseRecord> FetchUpcomingOpenHousesAsync(ListingSourceInfo source, [EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var openHouse in SampleData.OpenHouses(time.GetUtcNow().UtcDateTime))
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return openHouse;
        }
    }
}
