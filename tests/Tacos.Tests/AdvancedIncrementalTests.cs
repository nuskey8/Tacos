namespace Tacos.Tests;

public class AdvancedIncrementalTests
{
    [Test]
    public async Task MultiArgumentQueryTracksTypedInputs()
    {
        var database = new IncrementalDatabase();
        var first = database.CreateTestInput(10, 0, string.Empty, false);
        var second = database.CreateTestInput(20, 0, string.Empty, false);

        await Assert.That(database.AddInputs(first, second)).IsEqualTo(30);
        database.SetTestInputIntValue(second, 25);
        await Assert.That(database.AddInputs(first, second)).IsEqualTo(35);
    }

    [Test]
    public async Task TransactionPublishesTypedInputFieldsAtomically()
    {
        var database = new IncrementalDatabase();
        var first = database.CreateTestInput(10, 0, string.Empty, false);
        var second = database.CreateTestInput(20, 0, string.Empty, false);

        using (var update = database.BeginUpdate())
        {
            update.SetTestInputIntValue(first, 100);
            update.SetTestInputIntValue(second, 200);
            await Assert.That(database.AddInputs(first, second)).IsEqualTo(30);
            update.Commit();
        }

        await Assert.That(database.AddInputs(first, second)).IsEqualTo(300);
    }

    [Test]
    public async Task DurabilitySkipsUnrelatedLowInputChanges()
    {
        var database = new IncrementalDatabase();
        var high = database.CreateTestInput(3, 0, string.Empty, false);
        var low = database.CreateTestInput(10, 0, string.Empty, false);
        database.SetTestInputIntValue(high, 3, Durability.High);
        _ = database.HighResult(high);

        database.SetTestInputIntValue(low, 11, Durability.Low);

        await Assert.That(database.HighResult(high)).IsEqualTo(30);
        await Assert.That(database.HighExecutions).IsEqualTo(1);
    }

    [Test]
    public async Task PropertyComparerPreventsEquivalentInputChange()
    {
        var database = new IncrementalDatabase();
        var input = database.CreateTestInput(0, 0, "Tacos", false);
        using var before = database.CreateSnapshot();
        var revision = before.Revision;
        before.Dispose();

        database.SetTestInputStringValue(input, "TACOS");

        await Assert.That(database.GetTestInputStringValue(input)).IsEqualTo("Tacos");
        await Assert.That(database.CreateSnapshot().Revision).IsEqualTo(revision);
    }
}
