namespace Tacos;

public readonly struct TacosQueryResult<TValue>
{
    readonly object[] accumulations;

    internal TacosQueryResult(TValue value, object[] accumulations)
    {
        Value = value;
        this.accumulations = accumulations;
    }

    public TValue Value { get; }

    public IEnumerable<TAccumulation> GetAccumulated<TAccumulation>()
    {
        if (accumulations.Length == 0)
        {
            yield break;
        }

        foreach (var accumulation in accumulations)
        {
            if (accumulation is TAccumulation value)
            {
                yield return value;
            }
        }
    }
}
