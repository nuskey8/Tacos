using System.Collections.Concurrent;

namespace Tacos;

public sealed class QueryTable<TDatabase, TKey, TValue>
    where TKey : notnull
{
    readonly TDatabase database;
    readonly TacosRuntime runtime;
    readonly string queryName;
    readonly Func<TDatabase, TKey, TValue> compute;
    readonly Func<TDatabase, TKey, TValue>? cycleFallback;
    readonly int cycleMaxIterations;
    readonly IEqualityComparer<TValue> valueComparer;
    readonly ConcurrentDictionary<TKey, Entry> entries;

    public QueryTable(
        TDatabase database,
        TacosRuntime runtime,
        string queryName,
        Func<TDatabase, TKey, TValue> compute,
        IEqualityComparer<TKey>? keyComparer = null,
        IEqualityComparer<TValue>? valueComparer = null,
        Func<TDatabase, TKey, TValue>? cycleFallback = null,
        int cycleMaxIterations = 0
    )
    {
        this.database = database;
        this.runtime = runtime;
        this.queryName = queryName;
        this.compute = compute;
        this.cycleFallback = cycleFallback;
        this.cycleMaxIterations = cycleMaxIterations;
        this.valueComparer = valueComparer ?? EqualityComparer<TValue>.Default;
        entries = new ConcurrentDictionary<TKey, Entry>(
            keyComparer ?? EqualityComparer<TKey>.Default
        );
    }

    public TValue Get(TKey key)
    {
        using var read = runtime.EnterRead();
        if (!entries.TryGetValue(key, out var entry))
        {
            entry = entries.GetOrAdd(
                key,
                static (entryKey, table) => new Entry(table, entryKey),
                this
            );
        }

        var recovered = false;
        var value = cycleFallback is null
            ? entry.Get()
            : GetEntryRecoveringCycle(entry, key, out recovered);
        if (!recovered)
        {
            runtime.RecordDependency(entry);
            if (entry.HasAccumulations)
            {
                runtime.RecordAccumulations(entry.Accumulations);
            }
        }
        return value;
    }

    public TacosQueryResult<TValue> GetWithAccumulations(TKey key)
    {
        using var read = runtime.EnterRead();
        if (!entries.TryGetValue(key, out var entry))
        {
            entry = entries.GetOrAdd(
                key,
                static (entryKey, table) => new Entry(table, entryKey),
                this
            );
        }

        var recovered = false;
        var value = cycleFallback is null
            ? entry.Get()
            : GetEntryRecoveringCycle(entry, key, out recovered);
        if (!recovered)
        {
            runtime.RecordDependency(entry);
        }
        var accumulations = entry.Accumulations;
        if (!recovered)
        {
            runtime.RecordAccumulations(accumulations);
        }
        return new TacosQueryResult<TValue>(value, accumulations);
    }

    [System.Runtime.CompilerServices.MethodImpl(
        System.Runtime.CompilerServices.MethodImplOptions.NoInlining
    )]
    TValue GetEntryRecoveringCycle(Entry entry, TKey key, out bool recovered)
    {
        try
        {
            recovered = false;
            return entry.Get();
        }
        catch (TacosCycleException) when (cycleFallback is not null)
        {
            recovered = true;
            runtime.EmitCycleRecovered(queryName, runtime.Revision);
            return cycleFallback(database, key);
        }
    }

    public int Count => entries.Count;

    public void Clear() => entries.Clear();

    public int TrimOlderThan(long revision)
    {
        var removed = 0;
        foreach (var pair in entries)
        {
            if (pair.Value.VerifiedAt >= revision)
            {
                continue;
            }

            if (entries.TryRemove(pair.Key, out _))
            {
                removed++;
            }
        }

        return removed;
    }

    sealed class Entry(QueryTable<TDatabase, TKey, TValue> table, TKey key) : ITacosQueryDependency
    {
        readonly Lock gate = new();
        MemoSnapshot snapshot;
        bool hasValue;
        bool hasAccumulations;
        bool computing;
        bool participatedInCycle;
        TValue provisional = default!;

        public long ChangedAt
        {
            get
            {
                lock (gate)
                {
                    return snapshot.ChangedAt;
                }
            }
        }

        internal long VerifiedAt
        {
            get
            {
                lock (gate)
                {
                    return hasValue ? snapshot.VerifiedAt : 0;
                }
            }
        }

        internal object[] Accumulations
        {
            get
            {
                lock (gate)
                {
                    return hasValue ? snapshot.Accumulations : [];
                }
            }
        }

        internal bool HasAccumulations => Volatile.Read(ref hasAccumulations);

        public Durability Durability
        {
            get
            {
                lock (gate)
                {
                    return snapshot.Durability;
                }
            }
        }

        public string DisplayName => $"{table.queryName}({key})";

        public void Verify() => Get();

        internal TValue Get()
        {
            lock (gate)
            {
                var revision = table.runtime.Revision;
                if (computing && table.cycleMaxIterations > 0)
                {
                    participatedInCycle = true;
                    return provisional;
                }

                if (table.cycleMaxIterations > 0 && table.runtime.IsFixedPointIteration && hasValue)
                {
                    return RecomputeFixedPoint(revision, TacosExecutionReason.DependencyChanged);
                }
                if (hasValue && snapshot.VerifiedAt == revision)
                {
                    table.runtime.EmitMemoHit(table.queryName, revision);
                    return snapshot.Value;
                }

                if (
                    hasValue
                    && table.runtime.LastChangedAt(snapshot.Durability) <= snapshot.VerifiedAt
                )
                {
                    snapshot = snapshot.WithVerifiedAt(revision);
                    table.runtime.EmitValidatedGreen(table.queryName, revision);
                    return snapshot.Value;
                }

                if (hasValue && snapshot.Dependencies.AreGreen())
                {
                    snapshot = snapshot.WithValidation(
                        revision,
                        snapshot.Dependencies.CalculateDurability()
                    );
                    table.runtime.EmitValidatedGreen(table.queryName, revision);
                    return snapshot.Value;
                }

                return Recompute(
                    revision,
                    hasValue
                        ? TacosExecutionReason.DependencyChanged
                        : TacosExecutionReason.FirstExecution
                );
            }
        }

        TValue Recompute(long revision, TacosExecutionReason reason)
        {
            if (table.cycleMaxIterations > 0)
            {
                return RecomputeFixedPoint(revision, reason);
            }

            table.runtime.EmitWillExecute(table.queryName, revision, reason);
            var frame = table.runtime.BeginEvaluation(this);
            try
            {
                var nextValue = table.compute(table.database, key);
                var evaluation = table.runtime.EndEvaluation(frame);
                var nextDependencies = evaluation.Dependencies;
                var nextChangedAt =
                    !hasValue || !table.valueComparer.Equals(snapshot.Value, nextValue)
                        ? revision
                        : snapshot.ChangedAt;
                snapshot = new MemoSnapshot(
                    nextValue,
                    nextDependencies,
                    revision,
                    nextChangedAt,
                    nextDependencies.CalculateDurability(),
                    evaluation.Accumulations
                );
                Volatile.Write(ref hasAccumulations, evaluation.Accumulations.Length != 0);
                hasValue = true;
                table.runtime.EmitDidExecute(table.queryName, revision);
                if (nextChangedAt == revision)
                {
                    table.runtime.EmitValueChanged(table.queryName, revision);
                }
                return snapshot.Value;
            }
            catch
            {
                table.runtime.AbortEvaluation(frame);
                throw;
            }
        }

        TValue RecomputeFixedPoint(long revision, TacosExecutionReason reason)
        {
            table.runtime.EmitWillExecute(table.queryName, revision, reason);
            provisional = hasValue ? snapshot.Value : table.cycleFallback!(table.database, key);
            var finalEvaluation = default(EvaluationResult);
            var nextValue = provisional;
            table.runtime.EnterFixedPointIteration();
            try
            {
                for (var iteration = 0; iteration < table.cycleMaxIterations; iteration++)
                {
                    participatedInCycle = false;
                    var frame = table.runtime.BeginEvaluation(this);
                    try
                    {
                        computing = true;
                        nextValue = table.compute(table.database, key);
                        computing = false;
                        finalEvaluation = table.runtime.EndEvaluation(frame);
                    }
                    catch
                    {
                        computing = false;
                        table.runtime.AbortEvaluation(frame);
                        throw;
                    }

                    if (table.valueComparer.Equals(provisional, nextValue))
                    {
                        return PublishFixedPoint(nextValue, finalEvaluation, revision);
                    }

                    provisional = nextValue;
                    if (!participatedInCycle && iteration == 0)
                    {
                        return PublishFixedPoint(nextValue, finalEvaluation, revision);
                    }
                }
            }
            finally
            {
                table.runtime.ExitFixedPointIteration();
            }

            throw new TacosException(
                TacosErrorKind.FixedPointDidNotConverge,
                $"Fixed-point query '{DisplayName}' did not converge within {table.cycleMaxIterations} iterations."
            );
        }

        TValue PublishFixedPoint(TValue value, EvaluationResult evaluation, long revision)
        {
            var dependencies = evaluation.Dependencies;
            var changedAt =
                !hasValue || !table.valueComparer.Equals(snapshot.Value, value)
                    ? revision
                    : snapshot.ChangedAt;
            snapshot = new MemoSnapshot(
                value,
                dependencies,
                revision,
                changedAt,
                dependencies.CalculateDurability(),
                evaluation.Accumulations
            );
            hasValue = true;
            Volatile.Write(ref hasAccumulations, evaluation.Accumulations.Length != 0);
            table.runtime.EmitDidExecute(table.queryName, revision);
            if (changedAt == revision)
            {
                table.runtime.EmitValueChanged(table.queryName, revision);
            }
            return value;
        }

        readonly record struct MemoSnapshot(
            TValue Value,
            DependencySet Dependencies,
            long VerifiedAt,
            long ChangedAt,
            Durability Durability,
            object[] Accumulations
        )
        {
            internal MemoSnapshot WithVerifiedAt(long revision) =>
                this with
                {
                    VerifiedAt = revision,
                };

            internal MemoSnapshot WithValidation(long revision, Durability durability) =>
                this with
                {
                    VerifiedAt = revision,
                    Durability = durability,
                };
        }
    }
}
