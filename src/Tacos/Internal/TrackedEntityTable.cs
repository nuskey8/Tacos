namespace Tacos;

public sealed class TrackedEntityTable<TTag, TKey, TValue>
    where TKey : notnull
{
    readonly Lock gate = new();
    readonly Dictionary<EntityIdentity, int> ids;
    readonly List<Entry> entries = [];
    readonly TacosRuntime? runtime;
    readonly IEqualityComparer<TValue> valueComparer;
    readonly IEqualityComparer<TKey> keyComparer;
    readonly bool queryOwned;

    public TrackedEntityTable(IEqualityComparer<TKey>? comparer = null)
        : this(null, comparer, null, false, 0) { }

    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public TrackedEntityTable(
        TacosRuntime runtime,
        IEqualityComparer<TKey>? keyComparer = null,
        IEqualityComparer<TValue>? valueComparer = null,
        bool queryOwned = true
    )
        : this(runtime, keyComparer, valueComparer, queryOwned, 0) { }

    TrackedEntityTable(
        TacosRuntime? runtime,
        IEqualityComparer<TKey>? keyComparer,
        IEqualityComparer<TValue>? valueComparer,
        bool queryOwned,
        byte _
    )
    {
        this.runtime = runtime;
        this.valueComparer = valueComparer ?? EqualityComparer<TValue>.Default;
        this.keyComparer = keyComparer ?? EqualityComparer<TKey>.Default;
        this.queryOwned = queryOwned;
        ids = new Dictionary<EntityIdentity, int>(new EntityIdentityComparer(this.keyComparer));
    }

    public int Count
    {
        get
        {
            lock (gate)
            {
                return ids.Count;
            }
        }
    }

    public TrackedId<TValue> Track(TKey key, TValue value)
    {
        if (runtime is not null)
        {
            return runtime.TrackEntity(this, key, value);
        }

        return Apply(key, value, 0);
    }

    public bool TryResolve(TrackedId<TValue> id, out TValue value)
    {
        if (runtime is not null)
        {
            using var read = runtime.EnterRead();
            if (runtime.TryGetStagedEntity(this, id, out value))
            {
                return true;
            }

            Entry? dependency;
            lock (gate)
            {
                if (
                    !id.IsOwnedBy(this)
                    || (uint)id.Value >= (uint)entries.Count
                    || !entries[id.Value].IsAlive
                )
                {
                    value = default!;
                    return false;
                }

                dependency = entries[id.Value];
                value = dependency.Value;
            }

            runtime.RecordDependency(dependency);
            return true;
        }

        return TryResolveCore(id, out value);
    }

    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public TField GetField<TField>(
        TrackedId<TValue> id,
        int fieldId,
        Func<TValue, TField> selector,
        IEqualityComparer<TField>? comparer = null
    )
    {
        if (runtime is null)
        {
            if (!TryResolveCore(id, out var standaloneValue))
            {
                throw new KeyNotFoundException($"Tracked entity '{id}' is not alive.");
            }

            return selector(standaloneValue);
        }

        using var read = runtime.EnterRead();
        if (runtime.TryGetStagedEntity(this, id, out var stagedValue))
        {
            return selector(stagedValue);
        }

        FieldEntry<TField> field;
        lock (gate)
        {
            var entry = GetAliveEntry(id);
            if (!entry.Fields.TryGetValue(fieldId, out var existing))
            {
                field = new FieldEntry<TField>(
                    selector,
                    comparer ?? EqualityComparer<TField>.Default,
                    selector(entry.Value),
                    entry.ChangedAt
                );
                entry.Fields.Add(fieldId, field);
            }
            else
            {
                field = (FieldEntry<TField>)existing;
            }
        }

        runtime.RecordDependency(field);
        return field.Value;
    }

    internal bool IsChanged(TKey key, TValue value)
    {
        lock (gate)
        {
            return !ids.TryGetValue(new EntityIdentity(null, key), out var id)
                || !valueComparer.Equals(entries[id].Value, value);
        }
    }

    internal bool IsQueryOwned => queryOwned;

    internal TrackedId<TValue> Stage(EvaluationFrame frame, TKey key, TValue value, long revision)
    {
        var batch = frame.GetOrCreateEntityBatch(
            this,
            () => new EvaluationBatch(this, frame.Dependency, revision)
        );
        return batch.Track(key, value);
    }

    internal bool TryGetStaged(EvaluationFrame frame, TrackedId<TValue> id, out TValue value)
    {
        if (frame.TryGetEntityBatch<EvaluationBatch>(this, out var batch))
        {
            return batch!.TryResolve(id, out value);
        }

        value = default!;
        return false;
    }

    internal TrackedId<TValue> Apply(TKey key, TValue value, long revision)
    {
        lock (gate)
        {
            var identity = new EntityIdentity(null, key);
            if (ids.TryGetValue(identity, out var existing))
            {
                var entry = entries[existing];
                if (!valueComparer.Equals(entry.Value, value))
                {
                    entry.Value = value;
                    entry.ChangedAt = revision;
                    foreach (var field in entry.Fields.Values)
                    {
                        field.Update(value, revision);
                    }
                }

                return new TrackedId<TValue>(this, existing);
            }

            var id = entries.Count;
            entries.Add(new Entry(id, null, key, value, revision));
            ids.Add(identity, id);
            return new TrackedId<TValue>(this, id);
        }
    }

    bool TryResolveCore(TrackedId<TValue> id, out TValue value)
    {
        if (!id.IsOwnedBy(this))
        {
            value = default!;
            return false;
        }

        lock (gate)
        {
            if ((uint)id.Value < (uint)entries.Count && entries[id.Value].IsAlive)
            {
                value = entries[id.Value].Value;
                return true;
            }

            value = default!;
            return false;
        }
    }

    Entry GetAliveEntry(TrackedId<TValue> id)
    {
        if (
            !id.IsOwnedBy(this)
            || (uint)id.Value >= (uint)entries.Count
            || !entries[id.Value].IsAlive
        )
        {
            throw new KeyNotFoundException($"Tracked entity '{id}' is not alive.");
        }

        return entries[id.Value];
    }

    sealed class Entry(int id, object? owner, TKey key, TValue value, long changedAt)
        : ITacosDependency
    {
        internal int Id { get; } = id;
        internal object? Owner { get; } = owner;
        internal TKey Key { get; } = key;
        internal TValue Value { get; set; } = value;
        public long ChangedAt { get; internal set; } = changedAt;
        public Durability Durability => Durability.Low;
        internal bool IsAlive { get; set; } = true;
        internal Dictionary<int, IEntityField> Fields { get; } = [];

        public void Verify() { }
    }

    sealed class EvaluationBatch(
        TrackedEntityTable<TTag, TKey, TValue> table,
        ITacosQueryDependency owner,
        long revision
    ) : IEntityEvaluationBatch
    {
        readonly Dictionary<TKey, PendingEntity> pending = new(table.keyComparer);
        readonly HashSet<int> reservedIds = [];

        internal TrackedId<TValue> Track(TKey key, TValue value)
        {
            lock (table.gate)
            {
                if (pending.TryGetValue(key, out var existingPending))
                {
                    pending[key] = existingPending with { Value = value };
                    return new TrackedId<TValue>(table, existingPending.Id);
                }

                int id;
                var identity = new EntityIdentity(owner, key);
                if (table.ids.TryGetValue(identity, out var existing))
                {
                    id = existing;
                }
                else
                {
                    id = table.entries.Count;
                    var reserved = new Entry(id, owner, key, default!, revision)
                    {
                        IsAlive = false,
                    };
                    table.entries.Add(reserved);
                    table.ids.Add(identity, id);
                    reservedIds.Add(id);
                }

                pending.Add(key, new PendingEntity(id, value));
                return new TrackedId<TValue>(table, id);
            }
        }

        internal bool TryResolve(TrackedId<TValue> id, out TValue value)
        {
            if (!id.IsOwnedBy(table))
            {
                value = default!;
                return false;
            }

            foreach (var entity in pending.Values)
            {
                if (entity.Id == id.Value)
                {
                    value = entity.Value;
                    return true;
                }
            }

            value = default!;
            return false;
        }

        public void Commit(long commitRevision)
        {
            lock (table.gate)
            {
                var touched = new HashSet<int>();
                foreach (var staged in pending.Values)
                {
                    var entry = table.entries[staged.Id];
                    if (!entry.IsAlive || !table.valueComparer.Equals(entry.Value, staged.Value))
                    {
                        entry.Value = staged.Value;
                        entry.ChangedAt = commitRevision;
                        foreach (var field in entry.Fields.Values)
                        {
                            field.Update(staged.Value, commitRevision);
                        }
                    }
                    entry.IsAlive = true;
                    touched.Add(staged.Id);
                }

                foreach (var entry in table.entries)
                {
                    if (
                        !entry.IsAlive
                        || !ReferenceEquals(entry.Owner, owner)
                        || touched.Contains(entry.Id)
                    )
                    {
                        continue;
                    }

                    table.ids.Remove(new EntityIdentity(owner, entry.Key));
                    entry.IsAlive = false;
                    entry.ChangedAt = commitRevision;
                    foreach (var field in entry.Fields.Values)
                    {
                        field.MarkRemoved(commitRevision);
                    }
                }
            }
        }

        public void Abort()
        {
            lock (table.gate)
            {
                foreach (var id in reservedIds)
                {
                    var entry = table.entries[id];
                    if (
                        !entry.IsAlive
                        && table.ids.TryGetValue(
                            new EntityIdentity(owner, entry.Key),
                            out var mapped
                        )
                        && mapped == id
                    )
                    {
                        table.ids.Remove(new EntityIdentity(owner, entry.Key));
                    }
                }
            }
        }

        readonly record struct PendingEntity(int Id, TValue Value);
    }

    readonly record struct EntityIdentity(object? Owner, TKey Key);

    sealed class EntityIdentityComparer(IEqualityComparer<TKey> keyComparer)
        : IEqualityComparer<EntityIdentity>
    {
        public bool Equals(EntityIdentity x, EntityIdentity y) =>
            ReferenceEquals(x.Owner, y.Owner) && keyComparer.Equals(x.Key, y.Key);

        public int GetHashCode(EntityIdentity value) =>
            HashCode.Combine(
                value.Owner is null
                    ? 0
                    : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(value.Owner),
                keyComparer.GetHashCode(value.Key)
            );
    }

    interface IEntityField
    {
        void Update(TValue value, long revision);
        void MarkRemoved(long revision);
    }

    sealed class FieldEntry<TField>(
        Func<TValue, TField> selector,
        IEqualityComparer<TField> comparer,
        TField value,
        long changedAt
    ) : IEntityField, ITacosDependency
    {
        internal TField Value { get; private set; } = value;
        public long ChangedAt { get; private set; } = changedAt;
        public Durability Durability => Durability.Low;

        public void Verify() { }

        public void Update(TValue nextValue, long revision)
        {
            var nextField = selector(nextValue);
            if (!comparer.Equals(Value, nextField))
            {
                Value = nextField;
                ChangedAt = revision;
            }
        }

        public void MarkRemoved(long revision) => ChangedAt = revision;
    }
}
