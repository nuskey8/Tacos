namespace Tacos;

public enum TacosExecutionReason : byte
{
    FirstExecution,
    DependencyChanged,
}

public readonly record struct TacosMemoHitEventArgs(string QueryName, long Revision);

public readonly record struct TacosValidatedGreenEventArgs(string QueryName, long Revision);

public readonly record struct TacosWillExecuteEventArgs(
    string QueryName,
    long Revision,
    TacosExecutionReason ExecutionReason
);

public readonly record struct TacosDidExecuteEventArgs(string QueryName, long Revision);

public readonly record struct TacosValueChangedEventArgs(string QueryName, long Revision);

public readonly record struct TacosTransactionCommittedEventArgs(long Revision);

public readonly record struct TacosCancellationRequestedEventArgs(long Revision);

public readonly record struct TacosCachesMaintainedEventArgs(long Revision);

public readonly record struct TacosCycleRecoveredEventArgs(string QueryName, long Revision);

public interface ITacosObserver
{
    void OnMemoHit(in TacosMemoHitEventArgs args) { }

    void OnValidatedGreen(in TacosValidatedGreenEventArgs args) { }

    void OnWillExecute(in TacosWillExecuteEventArgs args) { }

    void OnDidExecute(in TacosDidExecuteEventArgs args) { }

    void OnValueChanged(in TacosValueChangedEventArgs args) { }

    void OnTransactionCommitted(in TacosTransactionCommittedEventArgs args) { }

    void OnCancellationRequested(in TacosCancellationRequestedEventArgs args) { }

    void OnCachesMaintained(in TacosCachesMaintainedEventArgs args) { }

    void OnCycleRecovered(in TacosCycleRecoveredEventArgs args) { }
}
