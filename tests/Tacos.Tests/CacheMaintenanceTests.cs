namespace Tacos.Tests;

public class CacheMaintenanceTests
{
    [Test]
    public async Task ClearCachesPreservesTypedInputs()
    {
        var database = new IncrementalDatabase();
        var input = database.CreateTestInput(7, 0, string.Empty, false);
        await Assert.That(database.Intermediate(input)).IsEqualTo(1);

        database.ClearCaches();

        await Assert.That(database.GetTestInputIntValue(input)).IsEqualTo(7);
        await Assert.That(database.Intermediate(input)).IsEqualTo(1);
        await Assert.That(database.IntermediateExecutions).IsEqualTo(2);
    }

    [Test]
    public async Task QuerySpecificClearOnlyRemovesSelectedTable()
    {
        var database = new IncrementalDatabase();
        var input = database.CreateTestInput(4, 0, string.Empty, false);
        _ = database.Intermediate(input);
        _ = database.Double(input);

        await Assert.That(database.ClearQueryCache("Intermediate")).IsTrue();
        _ = database.Intermediate(input);
        _ = database.Double(input);

        await Assert.That(database.IntermediateExecutions).IsEqualTo(2);
    }

    [Test]
    public async Task CacheStatisticsAndTrimUseTypedQueryEntries()
    {
        var database = new IncrementalDatabase();
        var first = database.CreateTestInput(10, 0, string.Empty, false);
        var second = database.CreateTestInput(20, 0, string.Empty, false);
        _ = database.Intermediate(first);
        _ = database.Intermediate(second);

        var statistics = database.GetCacheStatistics();
        await Assert.That(statistics.TotalEntryCount).IsEqualTo(2);

        database.SetTestInputIntValue(first, 11);
        await Assert.That(database.TrimCaches(0)).IsGreaterThanOrEqualTo(1);
    }
}
