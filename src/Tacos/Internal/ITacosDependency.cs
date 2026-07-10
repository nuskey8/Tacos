namespace Tacos;

internal interface ITacosDependency
{
    long ChangedAt { get; }
    Durability Durability { get; }
    void Verify();
}

internal interface ITacosQueryDependency : ITacosDependency
{
    string DisplayName { get; }
}

internal readonly record struct DependencyStamp(
    ITacosDependency Dependency,
    long ObservedChangedAt
);

internal readonly struct DependencySet
{
    readonly DependencyStamp first;
    readonly DependencyStamp second;
    readonly DependencyStamp third;
    readonly DependencyStamp fourth;
    readonly DependencyStamp[]? overflow;

    internal DependencySet(
        int count,
        DependencyStamp first,
        DependencyStamp second,
        DependencyStamp third,
        DependencyStamp fourth,
        DependencyStamp[]? overflow
    )
    {
        Count = count;
        this.first = first;
        this.second = second;
        this.third = third;
        this.fourth = fourth;
        this.overflow = overflow;
    }

    internal int Count { get; }

    internal DependencyStamp this[int index] =>
        index switch
        {
            0 => first,
            1 => second,
            2 => third,
            3 => fourth,
            _ when index < Count => overflow![index - 4],
            _ => throw new ArgumentOutOfRangeException(nameof(index)),
        };

    internal bool AreGreen()
    {
        for (var index = 0; index < Count; index++)
        {
            var stamp = this[index];
            stamp.Dependency.Verify();
            if (stamp.Dependency.ChangedAt != stamp.ObservedChangedAt)
            {
                return false;
            }
        }

        return true;
    }

    internal Durability CalculateDurability()
    {
        var durability = Durability.High;
        for (var index = 0; index < Count; index++)
        {
            var dependencyDurability = this[index].Dependency.Durability;
            if (dependencyDurability < durability)
            {
                durability = dependencyDurability;
            }
        }

        return durability;
    }
}
