using BenchmarkDotNet.Attributes;

namespace Tacos.Benchmarks;

[MemoryDiagnoser]
public class ChangeBenchmarks
{
    BenchmarkDatabase database = null!;
    int nextValue;
    int nextLow;
    BenchmarkInput value;
    BenchmarkInput high;
    BenchmarkInput low;

    [GlobalSetup]
    public void Setup()
    {
        database = new BenchmarkDatabase();
        value = database.CreateBenchmarkInput(0);
        high = database.CreateBenchmarkInput(10);
        low = database.CreateBenchmarkInput(0);
        database.SetBenchmarkInputValue(high, 10, Durability.High);
        _ = database.Display(value);
        _ = database.HighResult(high);
    }

    [Benchmark]
    public string GreenValidation()
    {
        nextValue += 2;
        database.SetBenchmarkInputValue(value, nextValue);
        return database.Display(value);
    }

    [Benchmark]
    public int RedRecomputation()
    {
        nextValue++;
        database.SetBenchmarkInputValue(value, nextValue);
        return database.Double(value);
    }

    [Benchmark]
    public int DurabilityShortcut()
    {
        database.SetBenchmarkInputValue(low, ++nextLow, Durability.Low);
        return database.HighResult(high);
    }
}
