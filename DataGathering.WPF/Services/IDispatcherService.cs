namespace DataGathering.WPF.Services;

public interface IDispatcherService
{
    Task InvokeAsync(Action action, CancellationToken cancellationToken = default);
}

