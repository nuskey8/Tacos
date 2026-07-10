namespace Tacos.Tests;

public class IncrementalTests
{
    [Test]
    public async Task Query_IsMemoizedWithinARevision()
    {
        var database = new IncrementalDatabase();
        var input = database.CreateTestInput(2, 0, string.Empty, false);

        var first = database.Result(input);
        var second = database.Result(input);

        await Assert.That(first).IsEqualTo("parity:0");
        await Assert.That(second).IsEqualTo(first);
        await Assert.That(database.IntermediateExecutions).IsEqualTo(1);
        await Assert.That(database.ResultExecutions).IsEqualTo(1);
    }

    [Test]
    public async Task GreenIntermediate_StopsChangePropagation()
    {
        var database = new IncrementalDatabase();
        var input = database.CreateTestInput(2, 0, string.Empty, false);
        _ = database.Result(input);

        database.SetTestInputIntValue(input, 4);
        var result = database.Result(input);

        await Assert.That(result).IsEqualTo("parity:0");
        await Assert.That(database.IntermediateExecutions).IsEqualTo(2);
        await Assert.That(database.ResultExecutions).IsEqualTo(1);
    }

    [Test]
    public async Task EqualInput_DoesNotInvalidateQueries()
    {
        var database = new IncrementalDatabase();
        var input = database.CreateTestInput(7, 0, string.Empty, false);
        _ = database.Result(input);

        database.SetTestInputIntValue(input, 7);
        _ = database.Result(input);

        await Assert.That(database.IntermediateExecutions).IsEqualTo(1);
        await Assert.That(database.ResultExecutions).IsEqualTo(1);
    }

    [Test]
    public async Task ExplicitImplementationName_IsSupported()
    {
        var database = new IncrementalDatabase();
        var input = database.CreateTestInput(21, 0, string.Empty, false);

        await Assert.That(database.Double(input)).IsEqualTo(42);
    }

    [Test]
    public async Task UnsetInput_Throws()
    {
        var database = new IncrementalDatabase();
        var action = () => database.GetTestInputIntValue(default);

        var exception = await Assert.That(action).Throws<TacosInputNotSetException>();
        await Assert.That(exception!.ErrorKind).IsEqualTo(TacosErrorKind.InputNotSet);
        await Assert.That(exception.QueryName).IsEqualTo("TestInput.IntValue");
    }

    [Test]
    public async Task Cycle_ReportsQueryPath()
    {
        var database = new IncrementalDatabase();
        var action = () => database.CycleA(1);

        var exception = await Assert.That(action).Throws<TacosCycleException>();
        await Assert.That(exception!.ErrorKind).IsEqualTo(TacosErrorKind.Cycle);
        await Assert.That(exception.Queries.Count).IsEqualTo(3);
        await Assert.That(exception.Message).Contains("CycleA(1) -> CycleB(1) -> CycleA(1)");
    }

    [Test]
    public async Task ConcurrentRequests_ComputeAKeyOnce()
    {
        var database = new IncrementalDatabase();
        var input = database.CreateTestInput(9, 0, string.Empty, false);

        var tasks = Enumerable.Range(0, 8).Select(_ => Task.Run(() => database.Slow(input)));
        var values = await Task.WhenAll(tasks);

        await Assert.That(values.Distinct().Single()).IsEqualTo(9);
        await Assert.That(database.SlowExecutions).IsEqualTo(1);
    }
}
