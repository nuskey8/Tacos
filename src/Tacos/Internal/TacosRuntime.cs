namespace Tacos;

public sealed class TacosRuntime
{
    [ThreadStatic]
    static List<EvaluationFrame>? evaluationStack;

    [ThreadStatic]
    static TacosRuntime? activeReadRuntime;

    [ThreadStatic]
    static int activeReadDepth;

    [ThreadStatic]
    static long activeReadCancellationVersion;

    [ThreadStatic]
    static EvaluationFrame? pooledEvaluationFrames;

    [ThreadStatic]
    static int fixedPointDepth;

    readonly RevisionGate revisionGate = new();
    readonly Lock cancellationGate = new();
    readonly Lock observerGate = new();
    readonly long[] durabilityChangedAt = [1, 1, 1];
    long revision = 1;
    long cancellationVersion;
    long cancellationSourceVersion = -1;
    CancellationTokenSource? cancellationSource;
    ObserverSubscription[] observerSubscriptions = [];

    public long Revision => Volatile.Read(ref revision);

    internal IDisposable SubscribeEvents(ITacosObserver observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        var subscription = new ObserverSubscription(this, observer);
        lock (observerGate)
        {
            var current = observerSubscriptions;
            var next = new ObserverSubscription[current.Length + 1];
            Array.Copy(current, next, current.Length);
            next[^1] = subscription;
            Volatile.Write(ref observerSubscriptions, next);
        }

        return subscription;
    }

    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public CancellationToken CancellationToken
    {
        get
        {
            lock (cancellationGate)
            {
                var version = Volatile.Read(ref cancellationVersion);
                if (cancellationSource is null || cancellationSourceVersion != version)
                {
                    cancellationSource = new CancellationTokenSource();
                    cancellationSourceVersion = version;
                }

                return cancellationSource.Token;
            }
        }
    }

    internal ReadLease EnterRead()
    {
        if (ReferenceEquals(activeReadRuntime, this))
        {
            ThrowIfCancellationRequested();
            activeReadDepth++;
            return new ReadLease(this, false);
        }

        if (activeReadRuntime is not null)
        {
            throw new TacosException(
                TacosErrorKind.CrossDatabaseQuery,
                "Nested queries across different Tacos databases are not supported."
            );
        }

        revisionGate.EnterRead();
        activeReadRuntime = this;
        activeReadDepth = 1;
        activeReadCancellationVersion = Volatile.Read(ref cancellationVersion);
        return new ReadLease(this, true);
    }

    public TacosUpdateTransaction BeginUpdate() => new(this);

    public TacosSnapshot Snapshot()
    {
        if (activeReadRuntime is not null)
        {
            throw new TacosException(
                TacosErrorKind.SnapshotDuringQuery,
                "A snapshot cannot be created while the current thread is evaluating a query."
            );
        }

        revisionGate.EnterRead();
        return new TacosSnapshot(this, Revision, Volatile.Read(ref cancellationVersion));
    }

    internal void EnterSnapshotRead(long snapshotCancellationVersion)
    {
        if (activeReadRuntime is not null)
        {
            throw new TacosException(
                TacosErrorKind.CrossDatabaseQuery,
                "A snapshot cannot be entered while the current thread is evaluating another query."
            );
        }

        if (IsCancellationRequested(snapshotCancellationVersion))
        {
            throw new OperationCanceledException(
                "The Tacos snapshot was cancelled because a newer revision was requested.",
                new CancellationToken(canceled: true)
            );
        }

        activeReadRuntime = this;
        activeReadDepth = 1;
        activeReadCancellationVersion = snapshotCancellationVersion;
    }

    internal bool IsCancellationRequested(long version) =>
        version != Volatile.Read(ref cancellationVersion);

    internal bool IsFixedPointIteration => fixedPointDepth != 0;

    internal void EnterFixedPointIteration() => fixedPointDepth++;

    internal void ExitFixedPointIteration() => fixedPointDepth--;

    internal void RequestCancellation()
    {
        var version = Interlocked.Increment(ref cancellationVersion);
        CancellationTokenSource? sourceToCancel = null;
        lock (cancellationGate)
        {
            if (cancellationSource is not null && cancellationSourceVersion < version)
            {
                sourceToCancel = cancellationSource;
                cancellationSource = null;
                cancellationSourceVersion = -1;
            }
        }

        if (sourceToCancel is not null)
        {
            try
            {
                sourceToCancel.Cancel(throwOnFirstException: false);
            }
            catch (AggregateException)
            {
                // Cancellation callback failures must not prevent a pending input write.
            }
        }

        EmitCancellationRequested(Revision);
    }

    internal void ThrowIfCancellationRequested()
    {
        if (
            ReferenceEquals(activeReadRuntime, this)
            && IsCancellationRequested(activeReadCancellationVersion)
        )
        {
            throw new OperationCanceledException(
                "The Tacos computation was cancelled because its result is no longer needed.",
                new CancellationToken(canceled: true)
            );
        }
    }

    internal void CommitSingle<TKey, TValue>(
        InputTable<TKey, TValue> table,
        TKey key,
        TValue value,
        Durability durability
    )
        where TKey : notnull
    {
        ThrowIfReadingDuringCommit();
        RequestCancellation();
        revisionGate.EnterWrite();
        try
        {
            if (!table.IsChanged(key, value, durability))
            {
                return;
            }

            var nextRevision = Interlocked.Increment(ref revision);
            table.Apply(key, value, durability, nextRevision);
            MarkDurabilityChanged(durability, nextRevision);
            EmitTransactionCommitted(nextRevision);
        }
        finally
        {
            revisionGate.ExitWrite();
        }
    }

    internal void Commit(IInputUpdate[] updates, int updateCount)
    {
        ThrowIfReadingDuringCommit();
        RequestCancellation();

        revisionGate.EnterWrite();
        try
        {
            var hasChanges = false;
            for (var index = 0; index < updateCount; index++)
            {
                if (updates[index].HasChange)
                {
                    hasChanges = true;
                    break;
                }
            }

            if (!hasChanges)
            {
                return;
            }

            var nextRevision = Interlocked.Increment(ref revision);
            for (var index = 0; index < updateCount; index++)
            {
                var update = updates[index];
                if (!update.HasChange)
                {
                    continue;
                }

                update.Apply(nextRevision);
                MarkDurabilityChanged(update.Durability, nextRevision);
            }

            EmitTransactionCommitted(nextRevision);
        }
        finally
        {
            revisionGate.ExitWrite();
        }
    }

    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public void MaintainCaches(Action maintenance)
    {
        ThrowIfReadingDuringCommit();
        RequestCancellation();
        revisionGate.EnterWrite();
        try
        {
            maintenance();
            EmitCachesMaintained(Revision);
        }
        finally
        {
            revisionGate.ExitWrite();
        }
    }

    internal TrackedId<TValue> TrackEntity<TTag, TKey, TValue>(
        TrackedEntityTable<TTag, TKey, TValue> table,
        TKey key,
        TValue value
    )
        where TKey : notnull
    {
        var stack = evaluationStack;
        if (table.IsQueryOwned && stack is { Count: > 0 })
        {
            var frame = stack[^1];
            return table.Stage(frame, key, value, Revision);
        }

        ThrowIfReadingDuringCommit();
        RequestCancellation();
        revisionGate.EnterWrite();
        try
        {
            if (!table.IsChanged(key, value))
            {
                return table.Apply(key, value, Revision);
            }

            var nextRevision = Interlocked.Increment(ref revision);
            var id = table.Apply(key, value, nextRevision);
            MarkDurabilityChanged(Durability.Low, nextRevision);
            EmitTransactionCommitted(nextRevision);
            return id;
        }
        finally
        {
            revisionGate.ExitWrite();
        }
    }

    internal bool TryGetStagedEntity<TTag, TKey, TValue>(
        TrackedEntityTable<TTag, TKey, TValue> table,
        TrackedId<TValue> id,
        out TValue value
    )
        where TKey : notnull
    {
        var stack = evaluationStack;
        if (stack is not null)
        {
            for (var index = stack.Count - 1; index >= 0; index--)
            {
                if (table.TryGetStaged(stack[index], id, out value))
                {
                    return true;
                }
            }
        }

        value = default!;
        return false;
    }

    internal long LastChangedAt(Durability durability) =>
        Volatile.Read(ref durabilityChangedAt[(int)durability]);

    internal EvaluationFrame BeginEvaluation(ITacosQueryDependency dependency)
    {
        var stack = evaluationStack ??= [];
        var cycleStart = -1;
        for (var index = stack.Count - 1; index >= 0; index--)
        {
            if (ReferenceEquals(stack[index].Dependency, dependency))
            {
                cycleStart = index;
                break;
            }
        }

        if (cycleStart >= 0)
        {
            var cycle = stack
                .Skip(cycleStart)
                .Select(frame => frame.Dependency.DisplayName)
                .Append(dependency.DisplayName)
                .ToArray();
            throw new TacosCycleException(cycle);
        }

        var frame = RentEvaluationFrame(dependency);
        stack.Add(frame);
        return frame;
    }

    internal EvaluationResult EndEvaluation(EvaluationFrame frame)
    {
        var stack = evaluationStack!;
        if (stack.Count == 0 || !ReferenceEquals(stack[^1], frame))
        {
            throw new TacosException(
                TacosErrorKind.InternalStateCorruption,
                "The Tacos evaluation stack is corrupted."
            );
        }

        frame.CommitEntityBatches(Revision);
        stack.RemoveAt(stack.Count - 1);
        var result = new EvaluationResult(frame.BuildDependencies(), frame.BuildAccumulations());
        ReturnEvaluationFrame(frame);
        return result;
    }

    internal void AbortEvaluation(EvaluationFrame frame)
    {
        var stack = evaluationStack;
        if (stack is not null && stack.Count != 0 && ReferenceEquals(stack[^1], frame))
        {
            frame.AbortEntityBatches();
            stack.RemoveAt(stack.Count - 1);
            ReturnEvaluationFrame(frame);
        }
    }

    internal void RecordDependency(ITacosDependency dependency)
    {
        var stack = evaluationStack;
        if (stack is null || stack.Count == 0)
        {
            return;
        }

        var frame = stack[^1];
        if (!ReferenceEquals(frame.Dependency, dependency))
        {
            frame.AddDependency(new DependencyStamp(dependency, dependency.ChangedAt));
        }
    }

    internal void RecordAccumulations(object[] accumulations)
    {
        var stack = evaluationStack;
        if (stack is null || stack.Count == 0 || accumulations.Length == 0)
        {
            return;
        }

        stack[^1].AddAccumulations(accumulations);
    }

    internal void Accumulate<T>(T value)
        where T : notnull
    {
        var stack = evaluationStack;
        if (stack is null || stack.Count == 0)
        {
            throw new TacosException(
                TacosErrorKind.AccumulationOutsideQuery,
                "Values can only be accumulated while a tracked query is executing."
            );
        }

        stack[^1].AddAccumulation(value);
    }

    void MarkDurabilityChanged(Durability durability, long changedAt)
    {
        for (var index = 0; index <= (int)durability; index++)
        {
            Volatile.Write(ref durabilityChangedAt[index], changedAt);
        }
    }

    internal void ExitRead(bool ownsLock)
    {
        if (!ReferenceEquals(activeReadRuntime, this) || activeReadDepth <= 0)
        {
            throw new TacosException(
                TacosErrorKind.InternalStateCorruption,
                "The Tacos read scope is corrupted."
            );
        }

        activeReadDepth--;
        if (!ownsLock)
        {
            return;
        }

        if (activeReadDepth != 0)
        {
            throw new TacosException(
                TacosErrorKind.InternalStateCorruption,
                "The outer Tacos read scope was disposed before a nested scope."
            );
        }

        activeReadRuntime = null;
        activeReadCancellationVersion = 0;
        revisionGate.ExitRead();
    }

    internal void ExitSnapshotRead()
    {
        if (!ReferenceEquals(activeReadRuntime, this) || activeReadDepth != 1)
        {
            throw new TacosException(
                TacosErrorKind.InternalStateCorruption,
                "The Tacos snapshot read scope is corrupted."
            );
        }

        activeReadRuntime = null;
        activeReadDepth = 0;
        activeReadCancellationVersion = 0;
    }

    internal void ExitSnapshotLease() => revisionGate.ExitRead();

    void ThrowIfReadingDuringCommit()
    {
        if (ReferenceEquals(activeReadRuntime, this))
        {
            throw new TacosException(
                TacosErrorKind.CommitDuringRead,
                "Inputs cannot be committed while the current thread holds a Tacos read scope."
            );
        }
    }

    static EvaluationFrame RentEvaluationFrame(ITacosQueryDependency dependency)
    {
        var frame = pooledEvaluationFrames;
        if (frame is null)
        {
            frame = new EvaluationFrame();
        }
        else
        {
            pooledEvaluationFrames = frame.NextPooled;
        }

        frame.Initialize(dependency);
        return frame;
    }

    static void ReturnEvaluationFrame(EvaluationFrame frame)
    {
        frame.Reset(pooledEvaluationFrames);
        pooledEvaluationFrames = frame;
    }

    internal void EmitMemoHit(string queryName, long eventRevision)
    {
        var subscriptions = Volatile.Read(ref observerSubscriptions);
        if (subscriptions.Length == 0)
            return;
        var args = new TacosMemoHitEventArgs(queryName, eventRevision);
        foreach (var subscription in subscriptions)
            subscription.Observer.OnMemoHit(in args);
    }

    internal void EmitValidatedGreen(string queryName, long eventRevision)
    {
        var subscriptions = Volatile.Read(ref observerSubscriptions);
        if (subscriptions.Length == 0)
            return;
        var args = new TacosValidatedGreenEventArgs(queryName, eventRevision);
        foreach (var subscription in subscriptions)
            subscription.Observer.OnValidatedGreen(in args);
    }

    internal void EmitWillExecute(
        string queryName,
        long eventRevision,
        TacosExecutionReason executionReason
    )
    {
        var subscriptions = Volatile.Read(ref observerSubscriptions);
        if (subscriptions.Length == 0)
            return;
        var args = new TacosWillExecuteEventArgs(queryName, eventRevision, executionReason);
        foreach (var subscription in subscriptions)
            subscription.Observer.OnWillExecute(in args);
    }

    internal void EmitDidExecute(string queryName, long eventRevision)
    {
        var subscriptions = Volatile.Read(ref observerSubscriptions);
        if (subscriptions.Length == 0)
            return;
        var args = new TacosDidExecuteEventArgs(queryName, eventRevision);
        foreach (var subscription in subscriptions)
            subscription.Observer.OnDidExecute(in args);
    }

    internal void EmitValueChanged(string queryName, long eventRevision)
    {
        var subscriptions = Volatile.Read(ref observerSubscriptions);
        if (subscriptions.Length == 0)
            return;
        var args = new TacosValueChangedEventArgs(queryName, eventRevision);
        foreach (var subscription in subscriptions)
            subscription.Observer.OnValueChanged(in args);
    }

    internal void EmitTransactionCommitted(long eventRevision)
    {
        var subscriptions = Volatile.Read(ref observerSubscriptions);
        if (subscriptions.Length == 0)
            return;
        var args = new TacosTransactionCommittedEventArgs(eventRevision);
        foreach (var subscription in subscriptions)
            subscription.Observer.OnTransactionCommitted(in args);
    }

    internal void EmitCancellationRequested(long eventRevision)
    {
        var subscriptions = Volatile.Read(ref observerSubscriptions);
        if (subscriptions.Length == 0)
            return;
        var args = new TacosCancellationRequestedEventArgs(eventRevision);
        foreach (var subscription in subscriptions)
            subscription.Observer.OnCancellationRequested(in args);
    }

    internal void EmitCachesMaintained(long eventRevision)
    {
        var subscriptions = Volatile.Read(ref observerSubscriptions);
        if (subscriptions.Length == 0)
            return;
        var args = new TacosCachesMaintainedEventArgs(eventRevision);
        foreach (var subscription in subscriptions)
            subscription.Observer.OnCachesMaintained(in args);
    }

    internal void EmitCycleRecovered(string queryName, long eventRevision)
    {
        var subscriptions = Volatile.Read(ref observerSubscriptions);
        if (subscriptions.Length == 0)
            return;
        var args = new TacosCycleRecoveredEventArgs(queryName, eventRevision);
        foreach (var subscription in subscriptions)
            subscription.Observer.OnCycleRecovered(in args);
    }

    void Unsubscribe(ObserverSubscription subscription)
    {
        lock (observerGate)
        {
            var current = observerSubscriptions;
            var index = Array.IndexOf(current, subscription);
            if (index < 0)
            {
                return;
            }

            if (current.Length == 1)
            {
                Volatile.Write(ref observerSubscriptions, []);
                return;
            }

            var next = new ObserverSubscription[current.Length - 1];
            Array.Copy(current, 0, next, 0, index);
            Array.Copy(current, index + 1, next, index, current.Length - index - 1);
            Volatile.Write(ref observerSubscriptions, next);
        }
    }

    sealed class ObserverSubscription(TacosRuntime runtime, ITacosObserver observer) : IDisposable
    {
        TacosRuntime? runtime = runtime;

        internal ITacosObserver Observer { get; } = observer;

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref runtime, null);
            owner?.Unsubscribe(this);
        }
    }
}

internal sealed class EvaluationFrame
{
    DependencyStamp first;
    DependencyStamp second;
    DependencyStamp third;
    DependencyStamp fourth;
    List<DependencyStamp>? overflow;
    List<object>? accumulations;
    Dictionary<object, IEntityEvaluationBatch>? entityBatches;

    internal ITacosQueryDependency Dependency { get; private set; } = null!;

    internal EvaluationFrame? NextPooled { get; private set; }

    internal int DependencyCount { get; private set; }

    internal void AddDependency(DependencyStamp dependency)
    {
        switch (DependencyCount)
        {
            case 0:
                first = dependency;
                break;
            case 1:
                second = dependency;
                break;
            case 2:
                third = dependency;
                break;
            case 3:
                fourth = dependency;
                break;
            default:
                (overflow ??= []).Add(dependency);
                break;
        }

        DependencyCount++;
    }

    internal DependencySet BuildDependencies() =>
        new(DependencyCount, first, second, third, fourth, overflow?.ToArray());

    internal object[] BuildAccumulations() => accumulations?.ToArray() ?? [];

    internal void AddAccumulation(object value) => (accumulations ??= []).Add(value);

    internal void AddAccumulations(object[] values)
    {
        var destination = accumulations ??= [];
        destination.AddRange(values);
    }

    internal TBatch GetOrCreateEntityBatch<TBatch>(object table, Func<TBatch> factory)
        where TBatch : class, IEntityEvaluationBatch
    {
        var batches = entityBatches ??= new Dictionary<object, IEntityEvaluationBatch>(
            ReferenceEqualityComparer.Instance
        );
        if (batches.TryGetValue(table, out var existing))
        {
            return (TBatch)existing;
        }

        var batch = factory();
        batches.Add(table, batch);
        return batch;
    }

    internal bool TryGetEntityBatch<TBatch>(object table, out TBatch? batch)
        where TBatch : class, IEntityEvaluationBatch
    {
        if (entityBatches is not null && entityBatches.TryGetValue(table, out var existing))
        {
            batch = (TBatch)existing;
            return true;
        }

        batch = null;
        return false;
    }

    internal void CommitEntityBatches(long revision)
    {
        if (entityBatches is null)
        {
            return;
        }

        foreach (var batch in entityBatches.Values)
        {
            batch.Commit(revision);
        }
    }

    internal void AbortEntityBatches()
    {
        if (entityBatches is null)
        {
            return;
        }

        foreach (var batch in entityBatches.Values)
        {
            batch.Abort();
        }
    }

    internal void Initialize(ITacosQueryDependency dependency)
    {
        Dependency = dependency;
        NextPooled = null;
    }

    internal void Reset(EvaluationFrame? nextPooled)
    {
        Dependency = null!;
        DependencyCount = 0;
        first = default;
        second = default;
        third = default;
        fourth = default;
        overflow?.Clear();
        accumulations?.Clear();
        entityBatches?.Clear();
        NextPooled = nextPooled;
    }
}

internal interface IEntityEvaluationBatch
{
    void Commit(long revision);
    void Abort();
}

internal readonly record struct EvaluationResult(
    DependencySet Dependencies,
    object[] Accumulations
);

internal readonly struct ReadLease(TacosRuntime runtime, bool ownsLock) : IDisposable
{
    public void Dispose() => runtime.ExitRead(ownsLock);
}
