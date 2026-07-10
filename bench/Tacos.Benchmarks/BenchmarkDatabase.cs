namespace Tacos.Benchmarks;

[TacosInput(typeof(BenchmarkInputData))]
public sealed partial class BenchmarkDatabase : TacosDatabase
{
    [Tracked]
    public partial int Double(BenchmarkInput input);

    [Tracked]
    public partial int StableParity(BenchmarkInput input);

    [Tracked]
    public partial string Display(BenchmarkInput input);

    [Tracked]
    public partial int Add(BenchmarkInput first, BenchmarkInput second);

    [Tracked]
    public partial int HighResult(BenchmarkInput input);

    int DoubleCore(BenchmarkInput input) => GetBenchmarkInputValue(input) * 2;

    int StableParityCore(BenchmarkInput input) => GetBenchmarkInputValue(input) & 1;

    string DisplayCore(BenchmarkInput input) => $"parity:{StableParity(input)}";

    int AddCore(BenchmarkInput first, BenchmarkInput second) =>
        GetBenchmarkInputValue(first) + GetBenchmarkInputValue(second);

    int HighResultCore(BenchmarkInput input) => GetBenchmarkInputValue(input) * 10;
}

[Input]
public readonly record struct BenchmarkInputData(int Value);
