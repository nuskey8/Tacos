namespace Tacos;

public readonly struct TrackedId<T> : IEquatable<TrackedId<T>>
{
    readonly object owner;

    internal TrackedId(object owner, int value)
    {
        this.owner = owner;
        Value = value;
    }

    public int Value { get; }

    public bool Equals(TrackedId<T> other) =>
        ReferenceEquals(owner, other.owner) && Value == other.Value;

    public override bool Equals(object? obj) => obj is TrackedId<T> other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(owner, Value);

    public static bool operator ==(TrackedId<T> left, TrackedId<T> right) => left.Equals(right);

    public static bool operator !=(TrackedId<T> left, TrackedId<T> right) => !left.Equals(right);

    public override string ToString() => Value.ToString();

    internal bool IsOwnedBy(object candidate) => ReferenceEquals(owner, candidate);
}
