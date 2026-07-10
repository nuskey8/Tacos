using BenchmarkDotNet.Attributes;

namespace Tacos.Benchmarks;

[MemoryDiagnoser]
public class UpdateAndConcurrencyBenchmarks
{
    BenchmarkDatabase database = null!;
    int nextValue;
    readonly BenchmarkInput[] inputs = new BenchmarkInput[128];

    [Params(1, 16, 128)]
    public int Count { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        database = new BenchmarkDatabase();
        for (var index = 0; index < 128; index++)
        {
            inputs[index] = database.CreateBenchmarkInput(index);
            _ = database.Double(inputs[index]);
        }
    }

    [Benchmark]
    public void TransactionCommit()
    {
        using var update = database.BeginUpdate();
        for (var index = 0; index < Count; index++)
        {
            update.SetBenchmarkInputValue(inputs[index], ++nextValue);
        }

        update.Commit();
    }

    [Benchmark]
    public int ParallelCacheHits()
    {
        var sum = 0;
        Parallel.For(
            0,
            Count,
            index => Interlocked.Add(ref sum, database.Double(inputs[index % 128]))
        );
        return sum;
    }
}
