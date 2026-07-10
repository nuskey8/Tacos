namespace Tacos;

public readonly struct InputId<T> : IEquatable<InputId<T>>
{
    readonly object? owner;

    internal InputId(object owner, int value)
    {
        this.owner = owner;
        Value = value;
    }

    public int Value { get; }

    public bool Equals(InputId<T> other) =>
        ReferenceEquals(owner, other.owner) && Value == other.Value;

    public override bool Equals(object? obj) => obj is InputId<T> other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(owner, Value);

    public static bool operator ==(InputId<T> left, InputId<T> right) => left.Equals(right);

    public static bool operator !=(InputId<T> left, InputId<T> right) => !left.Equals(right);

    public override string ToString() => Value.ToString();
}

[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed class InputIdPool<T>
{
    int nextId;

    public InputId<T> Create() => new(this, Interlocked.Increment(ref nextId) - 1);
}
