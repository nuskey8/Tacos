using System.Buffers;
using System.Collections.Concurrent;

namespace Tacos;

public sealed class TacosUpdateTransaction : IDisposable
{
    readonly TacosRuntime runtime;
    IInputUpdate[] updates = [];
    int updateCount;
    bool completed;

    internal TacosUpdateTransaction(TacosRuntime runtime)
    {
        this.runtime = runtime;
    }

    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public void Set<TKey, TValue>(
        InputTable<TKey, TValue> table,
        TKey key,
        TValue value,
        Durability durability
    )
        where TKey : notnull
    {
        ThrowIfCompleted();
        for (var index = 0; index < updateCount; index++)
        {
            if (
                updates[index] is InputUpdate<TKey, TValue> existing
                && existing.Matches(table, key)
            )
            {
                existing.Replace(value, durability);
                return;
            }
        }

        EnsureCapacity();
        updates[updateCount++] = table.CreateUpdate(key, value, durability);
    }

    public void Commit()
    {
        ThrowIfCompleted();
        try
        {
            runtime.Commit(updates, updateCount);
        }
        finally
        {
            completed = true;
            ReleaseUpdates();
        }
    }

    public void Dispose()
    {
        if (completed)
        {
            return;
        }

        completed = true;
        ReleaseUpdates();
    }

    void EnsureCapacity()
    {
        if (updateCount < updates.Length)
        {
            return;
        }

        var next = ArrayPool<IInputUpdate>.Shared.Rent(Math.Max(4, updateCount * 2));
        if (updateCount != 0)
        {
            Array.Copy(updates, next, updateCount);
            ArrayPool<IInputUpdate>.Shared.Return(updates, true);
        }

        updates = next;
    }

    void ThrowIfCompleted()
    {
        if (completed)
        {
            throw new TacosException(
                TacosErrorKind.TransactionCompleted,
                "The Tacos update transaction has already completed or been disposed."
            );
        }
    }

    void ReleaseUpdates()
    {
        for (var index = 0; index < updateCount; index++)
        {
            updates[index].Return();
            updates[index] = null!;
        }

        if (updates.Length != 0)
        {
            ArrayPool<IInputUpdate>.Shared.Return(updates, false);
            updates = [];
        }

        updateCount = 0;
    }
}

internal interface IInputUpdate
{
    bool HasChange { get; }

    Durability Durability { get; }

    void Apply(long revision);

    void Return();
}

internal sealed class InputUpdate<TKey, TValue> : IInputUpdate
    where TKey : notnull
{
    static readonly ConcurrentBag<InputUpdate<TKey, TValue>> Pool = [];

    InputTable<TKey, TValue> table = null!;
    TKey key = default!;
    TValue value = default!;

    public bool HasChange => table.IsChanged(key, value, Durability);

    public Durability Durability { get; private set; }

    internal static InputUpdate<TKey, TValue> Rent(
        InputTable<TKey, TValue> table,
        TKey key,
        TValue value,
        Durability durability
    )
    {
        if (!Pool.TryTake(out var update))
        {
            update = new InputUpdate<TKey, TValue>();
        }

        update.table = table;
        update.key = key;
        update.value = value;
        update.Durability = durability;
        return update;
    }

    public void Apply(long revision) => table.Apply(key, value, Durability, revision);

    public void Return()
    {
        table = null!;
        key = default!;
        value = default!;
        Durability = default;
        Pool.Add(this);
    }

    internal bool Matches(InputTable<TKey, TValue> otherTable, TKey otherKey) =>
        ReferenceEquals(table, otherTable) && table.KeyComparer.Equals(key, otherKey);

    internal void Replace(TValue nextValue, Durability nextDurability)
    {
        value = nextValue;
        Durability = nextDurability;
    }
}
