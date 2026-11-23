namespace DataGathering.WPF.Services;

public interface IPeriodicTimerService : IDisposable
{
    void Start(TimeSpan interval, Func<CancellationToken, Task> callback);
    void Stop();
}

