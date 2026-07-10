namespace Tacos;

public sealed class InputTable<TKey, TValue>
    where TKey : notnull
{
    readonly TacosRuntime runtime;
    readonly string queryName;
    readonly IEqualityComparer<TValue> valueComparer;
    readonly Dictionary<TKey, Entry> entries;

    public InputTable(
        TacosRuntime runtime,
        string queryName,
        IEqualityComparer<TKey>? keyComparer = null,
        IEqualityComparer<TValue>? valueComparer = null
    )
    {
        this.runtime = runtime;
        this.queryName = queryName;
        KeyComparer = keyComparer ?? EqualityComparer<TKey>.Default;
        this.valueComparer = valueComparer ?? EqualityComparer<TValue>.Default;
        entries = new Dictionary<TKey, Entry>(KeyComparer);
    }

    internal IEqualityComparer<TKey> KeyComparer { get; }

    public TValue Get(TKey key)
    {
        using var read = runtime.EnterRead();
        if (!entries.TryGetValue(key, out var entry))
        {
            throw new TacosInputNotSetException(queryName, key);
        }

        runtime.RecordDependency(entry);
        return entry.Value;
    }

    public void Set(TKey key, TValue value, Durability durability) =>
        runtime.CommitSingle(this, key, value, durability);

    internal InputUpdate<TKey, TValue> CreateUpdate(
        TKey key,
        TValue value,
        Durability durability
    ) => InputUpdate<TKey, TValue>.Rent(this, key, value, durability);

    internal bool IsChanged(TKey key, TValue value, Durability durability)
    {
        return !entries.TryGetValue(key, out var existing)
            || existing.Durability != durability
            || !valueComparer.Equals(existing.Value, value);
    }

    internal void Apply(TKey key, TValue value, Durability durability, long revision)
    {
        if (entries.TryGetValue(key, out var existing))
        {
            existing.Set(value, revision, durability);
        }
        else
        {
            entries.Add(key, new Entry(value, revision, durability));
        }
    }

    sealed class Entry(TValue value, long changedAt, Durability durability) : ITacosDependency
    {
        internal TValue Value { get; set; } = value;

        public long ChangedAt { get; set; } = changedAt;

        public Durability Durability { get; set; } = durability;

        public void Verify() { }

        internal void Set(TValue value, long changedAt, Durability durability)
        {
            Value = value;
            ChangedAt = changedAt;
            Durability = durability;
        }
    }
}
