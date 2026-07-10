namespace Tacos;

internal sealed class RevisionGate
{
    const int Writer = -1;

    int state;
    int waitingWriters;

    internal void EnterRead()
    {
        var spinner = new SpinWait();
        while (true)
        {
            while (Volatile.Read(ref waitingWriters) != 0)
            {
                spinner.SpinOnce();
            }

            var observed = Volatile.Read(ref state);
            if (
                observed >= 0
                && Interlocked.CompareExchange(ref state, observed + 1, observed) == observed
            )
            {
                return;
            }

            spinner.SpinOnce();
        }
    }

    internal void ExitRead()
    {
        if (Interlocked.Decrement(ref state) < 0)
        {
            throw new TacosException(
                TacosErrorKind.InternalStateCorruption,
                "A Tacos read lock was released incorrectly."
            );
        }
    }

    internal void EnterWrite()
    {
        Interlocked.Increment(ref waitingWriters);
        try
        {
            var spinner = new SpinWait();
            while (Interlocked.CompareExchange(ref state, Writer, 0) != 0)
            {
                spinner.SpinOnce();
            }
        }
        finally
        {
            Interlocked.Decrement(ref waitingWriters);
        }
    }

    internal void ExitWrite()
    {
        if (Interlocked.CompareExchange(ref state, 0, Writer) != Writer)
        {
            throw new TacosException(
                TacosErrorKind.InternalStateCorruption,
                "A Tacos write lock was released incorrectly."
            );
        }
    }
}
