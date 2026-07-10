namespace Tacos;

public readonly record struct TacosQueryCacheStatistics(string QueryName, int EntryCount);

public sealed class TacosCacheStatistics(long revision, TacosQueryCacheStatistics[] queries)
{
    public long Revision { get; } = revision;

    public int TotalEntryCount { get; } = queries.Sum(query => query.EntryCount);

    public IReadOnlyList<TacosQueryCacheStatistics> Queries { get; } = queries;
}
