namespace Tacos;

public readonly struct InternId<T> : IEquatable<InternId<T>>
{
    readonly object owner;

    internal InternId(object owner, int value)
    {
        this.owner = owner;
        Value = value;
    }

    public int Value { get; }

    public bool Equals(InternId<T> other) =>
        ReferenceEquals(owner, other.owner) && Value == other.Value;

    public override bool Equals(object? obj) => obj is InternId<T> other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(owner, Value);

    public static bool operator ==(InternId<T> left, InternId<T> right) => left.Equals(right);

    public static bool operator !=(InternId<T> left, InternId<T> right) => !left.Equals(right);

    public override string ToString() => Value.ToString();

    internal bool IsOwnedBy(object candidate) => ReferenceEquals(owner, candidate);
}
