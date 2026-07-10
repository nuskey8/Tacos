namespace Tacos;

public sealed class TacosInternPool<TTag, TValue>(IEqualityComparer<TValue>? comparer = null)
    where TValue : notnull
{
    readonly Lock gate = new();
    readonly Dictionary<TValue, int> ids = [with(comparer ?? EqualityComparer<TValue>.Default)];
    readonly List<TValue> values = [];

    public int Count
    {
        get
        {
            lock (gate)
            {
                return values.Count;
            }
        }
    }

    public InternId<TValue> Intern(TValue value)
    {
        lock (gate)
        {
            if (ids.TryGetValue(value, out var existing))
            {
                return new InternId<TValue>(this, existing);
            }

            var id = values.Count;
            values.Add(value);
            ids.Add(value, id);
            return new InternId<TValue>(this, id);
        }
    }

    public TValue Resolve(InternId<TValue> id)
    {
        if (!id.IsOwnedBy(this))
        {
            throw new ArgumentException("The intern ID belongs to a different pool.", nameof(id));
        }

        lock (gate)
        {
            return values[id.Value];
        }
    }
}
