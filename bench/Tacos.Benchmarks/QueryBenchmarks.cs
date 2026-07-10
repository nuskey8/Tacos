using BenchmarkDotNet.Attributes;

namespace Tacos.Benchmarks;

[MemoryDiagnoser]
public class QueryBenchmarks
{
    BenchmarkDatabase database = null!;
    Dictionary<int, int> dictionary = null!;
    BenchmarkInput value;
    BenchmarkInput first;
    BenchmarkInput second;

    [GlobalSetup]
    public void Setup()
    {
        database = new BenchmarkDatabase();
        value = database.CreateBenchmarkInput(21);
        first = database.CreateBenchmarkInput(10);
        second = database.CreateBenchmarkInput(20);
        _ = database.Double(value);
        _ = database.Add(first, second);
        dictionary = new Dictionary<int, int> { [1] = 42 };
    }

    [Benchmark(Baseline = true)]
    public int DictionaryHit() => dictionary[1];

    [Benchmark]
    public int TrackedCacheHit() => database.Double(value);

    [Benchmark]
    public int MultipleArgumentCacheHit() => database.Add(first, second);
}
