using System.Collections.Concurrent;

namespace Tacos.Tests;

public class TypedRuntimeTests
{
    [Test]
    public async Task GeneratedInternAndTrackedTypesUseDedicatedIds()
    {
        var database = new IncrementalDatabase();
        Identifier first = database.InternIdentifier("name");
        Identifier same = database.InternIdentifier("name");
        Symbol symbol = database.CreateSymbol("key", "Name", "Type");

        await Assert.That(first).IsEqualTo(same);
        await Assert.That(database.GetIdentifierValue(first)).IsEqualTo("name");
        await Assert.That(database.GetSymbolName(symbol)).IsEqualTo("Name");
    }

    [Test]
    public async Task InputFieldsInvalidateOnlyTheirReaders()
    {
        var database = new IncrementalDatabase();
        var file = database.CreateFile("main.cs", "a");
        _ = database.FilePathLength(file);
        _ = database.FileTextLength(file);

        database.SetFileText(file, "longer");

        await Assert.That(database.FilePathLength(file)).IsEqualTo(7);
        await Assert.That(database.FileTextLength(file)).IsEqualTo(6);
        await Assert.That(database.FilePathExecutions).IsEqualTo(1);
        await Assert.That(database.FileTextExecutions).IsEqualTo(2);
    }

    [Test]
    public async Task PendingTypedInputWriteCancelsRunningQuery()
    {
        var database = new IncrementalDatabase();
        var input = database.CreateTestInput(1, 0, string.Empty, false);
        var computation = Task.Run(() => database.Cancellable(input));
        database.CancellableStarted.Wait(TimeSpan.FromSeconds(10));

        var write = Task.Run(() => database.SetTestInputIntValue(input, 2));
        await Assert.That(async () => await computation).Throws<OperationCanceledException>();
        await write.WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.That(database.GetTestInputIntValue(input)).IsEqualTo(2);
    }

    [Test]
    public async Task ObserverReportsTypedQueryExecutionReasons()
    {
        var database = new IncrementalDatabase();
        var observer = new RecordingObserver();
        using var subscription = database.SubscribeEvents(observer);
        var input = database.CreateTestInput(1, 0, string.Empty, false);
        _ = database.Double(input);
        database.SetTestInputIntValue(input, 2);
        _ = database.Double(input);

        await Assert
            .That(
                observer.Executions.Any(item =>
                    item.ExecutionReason == TacosExecutionReason.FirstExecution
                )
            )
            .IsTrue();
        await Assert
            .That(
                observer.Executions.Any(item =>
                    item.ExecutionReason == TacosExecutionReason.DependencyChanged
                )
            )
            .IsTrue();
    }

    [Test]
    public async Task FixedPointCyclesConvergeOrReportNonConvergence()
    {
        var database = new IncrementalDatabase();
        await Assert.That(database.FixedCycleA(1)).IsEqualTo(3);
        var exception = await Assert
            .That(() => database.NonConvergingCycle(1))
            .Throws<TacosException>();
        await Assert.That(exception!.ErrorKind).IsEqualTo(TacosErrorKind.FixedPointDidNotConverge);
    }

    sealed class RecordingObserver : ITacosObserver
    {
        internal ConcurrentQueue<TacosWillExecuteEventArgs> Executions { get; } = new();

        public void OnWillExecute(in TacosWillExecuteEventArgs args) => Executions.Enqueue(args);
    }
}
