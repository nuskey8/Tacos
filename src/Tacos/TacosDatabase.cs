namespace Tacos;

public abstract class TacosDatabase
{
    protected TacosRuntime Runtime { get; } = new();

    public IDisposable SubscribeEvents(ITacosObserver observer) =>
        Runtime.SubscribeEvents(observer);

    public void RequestCancellation() => Runtime.RequestCancellation();

    protected void Accumulate<T>(T value)
        where T : notnull => Runtime.Accumulate(value);
}
