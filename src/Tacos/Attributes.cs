namespace Tacos;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
public sealed class InputAttribute : Attribute;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
public sealed class InternedAttribute : Attribute;

[AttributeUsage(
    AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Method,
    Inherited = false
)]
public sealed class TrackedAttribute : Attribute
{
    public string? Implementation { get; init; }
    public string? CycleFallback { get; init; }
    public int CycleMaxIterations { get; init; }
}

[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class IdentityAttribute : Attribute;

[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class TacosInputAttribute(Type inputType) : Attribute
{
    public Type InputType { get; } = inputType;
}

[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class TacosInternAttribute(Type internedType) : Attribute
{
    public Type InternedType { get; } = internedType;
}

[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class TacosTrackedAttribute(Type trackedType) : Attribute
{
    public Type TrackedType { get; } = trackedType;
}

[AttributeUsage(AttributeTargets.Method | AttributeTargets.Property, Inherited = false)]
public sealed class TacosComparerAttribute(Type comparerType) : Attribute
{
    public Type ComparerType { get; } = comparerType;
}

[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class TacosKeyComparerAttribute(Type comparerType) : Attribute
{
    public Type ComparerType { get; } = comparerType;
}
