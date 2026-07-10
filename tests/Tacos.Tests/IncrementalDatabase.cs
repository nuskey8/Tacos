namespace Tacos.Tests;

[TacosInput(typeof(FileData))]
[TacosInput(typeof(TestInputData))]
[TacosIntern(typeof(IdentifierData))]
[TacosTracked(typeof(SymbolData))]
public sealed partial class IncrementalDatabase : TacosDatabase
{
    int intermediateExecutions;
    int resultExecutions;
    int slowExecutions;
    int highExecutions;
    int selectedExecutions;
    int flakyExecutions;
    int activeSlowExecutions;
    int maximumConcurrentSlowExecutions;
    int symbolNameExecutions;
    int symbolTypeExecutions;
    int filePathExecutions;
    int fileTextExecutions;
    readonly ManualResetEventSlim cancellableStarted = new();

    public int IntermediateExecutions => Volatile.Read(ref intermediateExecutions);

    public int ResultExecutions => Volatile.Read(ref resultExecutions);

    public int SlowExecutions => Volatile.Read(ref slowExecutions);

    public int HighExecutions => Volatile.Read(ref highExecutions);

    public int SelectedExecutions => Volatile.Read(ref selectedExecutions);

    public int FlakyExecutions => Volatile.Read(ref flakyExecutions);

    public int MaximumConcurrentSlowExecutions =>
        Volatile.Read(ref maximumConcurrentSlowExecutions);

    public ManualResetEventSlim CancellableStarted => cancellableStarted;

    public int SymbolNameExecutions => Volatile.Read(ref symbolNameExecutions);

    public int SymbolTypeExecutions => Volatile.Read(ref symbolTypeExecutions);

    public int FilePathExecutions => Volatile.Read(ref filePathExecutions);

    public int FileTextExecutions => Volatile.Read(ref fileTextExecutions);

    [Tracked]
    public partial int Intermediate(TestInput input);

    [Tracked]
    public partial string Result(TestInput input);

    [Tracked(Implementation = nameof(ComputeDouble))]
    public partial int Double(TestInput input);

    [Tracked]
    public partial int Slow(TestInput input);

    [Tracked]
    public partial int CycleA(int key);

    [Tracked]
    public partial int CycleB(int key);

    [Tracked]
    public partial int AddInputs(TestInput first, TestInput second);

    [Tracked]
    public partial int ReadInput(TestInput input);

    [Tracked]
    public partial int HighResult(TestInput input);

    [Tracked]
    public partial int Selected(TestInput input);

    [Tracked]
    public partial int Flaky(TestInput input);

    [Tracked]
    public partial int SumSix(
        TestInput a,
        TestInput b,
        TestInput c,
        TestInput d,
        TestInput e,
        TestInput f
    );

    [Tracked]
    public partial int Cancellable(TestInput input);

    [Tracked]
    public partial int Check(TestInput input);

    [Tracked]
    public partial int CheckPair(TestInput first, TestInput second);

    [Tracked(CycleFallback = nameof(RecoverCycleFallback))]
    public partial int RecoverCycleA(int key);

    [Tracked]
    public partial int RecoverCycleB(int key);

    [Tracked(CycleFallback = nameof(FixedPointZero), CycleMaxIterations = 16)]
    public partial int FixedCycleA(int key);

    [Tracked(CycleFallback = nameof(FixedPointZero), CycleMaxIterations = 16)]
    public partial int FixedCycleB(int key);

    [Tracked(CycleFallback = nameof(FixedPointZero), CycleMaxIterations = 4)]
    public partial int NonConvergingCycle(int key);

    [Tracked]
    public partial int SymbolNameLength(Symbol id);

    [Tracked]
    public partial int SymbolTypeLength(Symbol id);

    [Tracked]
    public partial Symbol[] ProduceSymbols(TestInput count);

    [Tracked]
    public partial int ProduceAndReadSymbol(int group);

    [Tracked]
    public partial int StageSymbolThenFail(int group);

    [Tracked]
    public partial int FilePathLength(SourceFile id);

    [Tracked]
    public partial int FileTextLength(SourceFile id);

    [Tracked]
    public partial Symbol ProduceSharedSymbol(TestInput owner);

    int IntermediateCore(TestInput input)
    {
        Interlocked.Increment(ref intermediateExecutions);
        return GetTestInputIntValue(input) % 2;
    }

    string ResultCore(TestInput input)
    {
        Interlocked.Increment(ref resultExecutions);
        return $"parity:{Intermediate(input)}";
    }

    int ComputeDouble(TestInput input) => GetTestInputIntValue(input) * 2;

    int SlowCore(TestInput input)
    {
        Interlocked.Increment(ref slowExecutions);
        var active = Interlocked.Increment(ref activeSlowExecutions);
        int observedMaximum;
        do
        {
            observedMaximum = Volatile.Read(ref maximumConcurrentSlowExecutions);
        } while (
            active > observedMaximum
            && Interlocked.CompareExchange(
                ref maximumConcurrentSlowExecutions,
                active,
                observedMaximum
            ) != observedMaximum
        );

        try
        {
            Thread.Sleep(30);
            return GetTestInputIntValue(input);
        }
        finally
        {
            Interlocked.Decrement(ref activeSlowExecutions);
        }
    }

    int CycleACore(int key) => CycleB(key);

    int CycleBCore(int key) => CycleA(key);

    int AddInputsCore(TestInput first, TestInput second) =>
        GetTestInputIntValue(first) + GetTestInputIntValue(second);

    int ReadInputCore(TestInput input) => GetTestInputIntValue(input);

    int HighResultCore(TestInput input)
    {
        Interlocked.Increment(ref highExecutions);
        return GetTestInputIntValue(input) * 10;
    }

    int SelectedCore(TestInput input)
    {
        Interlocked.Increment(ref selectedExecutions);
        return GetTestInputBoolValue(input)
            ? GetTestInputIntValue(input)
            : GetTestInputSecondIntValue(input);
    }

    int FlakyCore(TestInput input)
    {
        if (Interlocked.Increment(ref flakyExecutions) == 1)
        {
            throw new InvalidOperationException("transient failure");
        }

        return GetTestInputIntValue(input);
    }

    int SumSixCore(TestInput a, TestInput b, TestInput c, TestInput d, TestInput e, TestInput f) =>
        GetTestInputIntValue(a)
        + GetTestInputIntValue(b)
        + GetTestInputIntValue(c)
        + GetTestInputIntValue(d)
        + GetTestInputIntValue(e)
        + GetTestInputIntValue(f);

    int CancellableCore(TestInput input, CancellationToken cancellationToken)
    {
        var value = GetTestInputIntValue(input);
        cancellableStarted.Set();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Thread.SpinWait(100);
            if (value == int.MinValue)
            {
                return value;
            }
        }
    }

    int CheckCore(TestInput input)
    {
        var value = GetTestInputIntValue(input);
        if (value < 0)
        {
            Accumulate(new TestDiagnostic(input.Value, "value must be non-negative"));
        }

        return value;
    }

    int CheckPairCore(TestInput first, TestInput second) => Check(first) + Check(second);

    int RecoverCycleACore(int key) => RecoverCycleB(key) + 1;

    int RecoverCycleBCore(int key) => RecoverCycleA(key) + 1;

    int RecoverCycleFallback(int key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return 0;
    }

    int FixedCycleACore(int key) => Math.Min(FixedCycleB(key) + 1, 3);

    int FixedCycleBCore(int key) => Math.Min(FixedCycleA(key) + 1, 3);

    int NonConvergingCycleCore(int key) => NonConvergingCycle(key) == 0 ? 1 : 0;

    int FixedPointZero(int key) => 0;

    int SymbolNameLengthCore(Symbol id)
    {
        Interlocked.Increment(ref symbolNameExecutions);
        return GetSymbolName(id).Length;
    }

    int SymbolTypeLengthCore(Symbol id)
    {
        Interlocked.Increment(ref symbolTypeExecutions);
        return GetSymbolTypeName(id).Length;
    }

    Symbol[] ProduceSymbolsCore(TestInput countInput)
    {
        var count = GetTestInputIntValue(countInput);
        var result = new Symbol[count];
        for (var index = 0; index < count; index++)
        {
            result[index] = CreateSymbol($"{countInput.Value}:{index}", $"Symbol{index}", "Type");
        }

        return result;
    }

    int ProduceAndReadSymbolCore(int group)
    {
        var id = CreateSymbol($"immediate:{group}", "Immediate", "Type");
        return GetSymbolName(id).Length;
    }

    int StageSymbolThenFailCore(int group)
    {
        _ = CreateSymbol($"rollback:{group}", "Changed", "Type");
        throw new InvalidOperationException("failure after staging");
    }

    int FilePathLengthCore(SourceFile id)
    {
        Interlocked.Increment(ref filePathExecutions);
        return GetFilePath(id).Length;
    }

    int FileTextLengthCore(SourceFile id)
    {
        Interlocked.Increment(ref fileTextExecutions);
        return GetFileText(id).Length;
    }

    Symbol ProduceSharedSymbolCore(TestInput owner) =>
        CreateSymbol("shared", $"Owner{GetTestInputIntValue(owner)}", "Type");
}

public readonly record struct TestDiagnostic(int Key, string Message);

[Interned]
public readonly record struct IdentifierData(string Value);

[Tracked]
public readonly record struct SymbolData(
    [property: Identity] string Key,
    string Name,
    string TypeName
);

[Input]
public readonly record struct FileData(string Path, string Text);

[Input]
public readonly record struct TestInputData(
    int IntValue,
    int SecondIntValue,
    [property: TacosComparer(typeof(CaseInsensitiveStringComparer))] string StringValue,
    bool BoolValue
);

public sealed class CaseInsensitiveStringComparer : IEqualityComparer<string>
{
    public bool Equals(string? x, string? y) => StringComparer.OrdinalIgnoreCase.Equals(x, y);

    public int GetHashCode(string obj) => StringComparer.OrdinalIgnoreCase.GetHashCode(obj);
}
