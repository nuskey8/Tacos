namespace Tacos;

public sealed class TacosSnapshot : IDisposable
{
    readonly TacosRuntime runtime;
    readonly object gate = new();
    readonly long cancellationVersion;
    int activeReaders;
    bool disposing;
    bool disposed;

    internal TacosSnapshot(TacosRuntime runtime, long revision, long cancellationVersion)
    {
        this.runtime = runtime;
        this.cancellationVersion = cancellationVersion;
        Revision = revision;
    }

    public long Revision { get; }

    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public TacosSnapshotReadScope EnterRead()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposing || disposed, this);
            activeReaders++;
        }

        try
        {
            runtime.EnterSnapshotRead(cancellationVersion);
            return new TacosSnapshotReadScope(this, runtime);
        }
        catch
        {
            ExitReader();
            throw;
        }
    }

    public void Dispose()
    {
        var releaseLease = false;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            if (disposing)
            {
                while (!disposed)
                {
                    Monitor.Wait(gate);
                }
                return;
            }

            disposing = true;
            while (activeReaders != 0)
            {
                Monitor.Wait(gate);
            }
            disposed = true;
            releaseLease = true;
            Monitor.PulseAll(gate);
        }

        if (releaseLease)
        {
            runtime.ExitSnapshotLease();
        }
    }

    internal void ExitReader()
    {
        lock (gate)
        {
            activeReaders--;
            if (activeReaders == 0)
            {
                Monitor.PulseAll(gate);
            }
        }
    }
}

[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public readonly struct TacosSnapshotReadScope(TacosSnapshot snapshot, TacosRuntime runtime)
    : IDisposable
{
    public void Dispose()
    {
        runtime.ExitSnapshotRead();
        snapshot.ExitReader();
    }
}
