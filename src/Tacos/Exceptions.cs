namespace Tacos;

public enum TacosErrorKind : byte
{
    Cycle,
    InputNotSet,
    CrossDatabaseQuery,
    CommitDuringRead,
    SnapshotDuringQuery,
    FixedPointDidNotConverge,
    TransactionCompleted,
    InternalStateCorruption,
    AccumulationOutsideQuery,
}

public class TacosException : Exception
{
    internal TacosException(
        TacosErrorKind errorKind,
        string message,
        Exception? innerException = null
    )
        : base(message, innerException)
    {
        ErrorKind = errorKind;
    }

    public TacosErrorKind ErrorKind { get; }
}

public sealed class TacosInputNotSetException : TacosException
{
    public TacosInputNotSetException(string queryName, object? key)
        : base(TacosErrorKind.InputNotSet, $"Input '{queryName}' has not been set for key '{key}'.")
    {
        QueryName = queryName;
        Key = key;
    }

    public string QueryName { get; }

    public object? Key { get; }
}

public sealed class TacosCycleException : TacosException
{
    internal TacosCycleException(IReadOnlyList<string> queries)
        : base(TacosErrorKind.Cycle, $"A query cycle was detected: {string.Join(" -> ", queries)}")
    {
        Queries = queries;
    }

    public IReadOnlyList<string> Queries { get; }
}
