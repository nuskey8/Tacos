namespace Tacos.Tests;

[TacosIntern(typeof(IdentifierData))]
[TacosIntern(typeof(DefaultNamedData))]
public sealed partial class SecondaryDatabase : TacosDatabase
{
    [Tracked]
    public partial int Identity(int value);

    int IdentityCore(int value) => value;
}

[Interned]
public readonly record struct DefaultNamedData(string Value);
