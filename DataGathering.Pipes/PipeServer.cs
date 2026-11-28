using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace DataGathering.Pipes;

public class PipeServer : IPipeServer, IDisposable
{
    private const int MaxNumberOfServerInstances = 32;
    private readonly string _pipeName;
    private readonly ConcurrentDictionary<string, InternalPipeServer> _servers = new();
    private readonly ILogger<PipeServer> _logger;
    private readonly ILoggerFactory _logFactory;
    private int _waitingListeners;
    private volatile bool _stopped;
    private bool _disposed;

    public PipeServer(string serverName, ILogger<PipeServer> logger, ILoggerFactory loggerFactory)
    {
        _logFactory = loggerFactory;
        _logger = logger;
        _pipeName = serverName;
    }

    public event EventHandler<MessageReceivedEventArgs>? MessageReceivedEvent;
    public event EventHandler<ClientConnectedEventArgs>? ClientConnectedEvent;
    public event EventHandler<ClientDisconnectedEventArgs>? ClientDisconnectedEvent;

    public string ServerId => _pipeName;

    public int ConnectedClientCount => _servers.Values.Count(s => s.IsConnected);

    public IReadOnlyCollection<string> GetConnectedClientIds() =>
        _servers.Where(kv => kv.Value.IsConnected).Select(kv => kv.Key).ToList();

    public void Start()
    {
        _stopped = false;
        StartNamedPipeServer();
    }

    public void Stop()
    {
        _stopped = true;
        foreach (var kv in _servers.ToArray())
        {
            if (_servers.TryRemove(kv.Key, out var server))
            {
                try
                {
                    UnregisterFromServerEvents(server);
                    server.Dispose();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to stop pipe server instance {ClientId}.", kv.Key);
                }
            }
        }
    }

    private void StartNamedPipeServer()
    {
        if (_stopped || _disposed) return;

        // Avoid exceeding MaxNumberOfServerInstances concurrently
        if (_servers.Count >= MaxNumberOfServerInstances)
        {
            _logger.LogWarning("PipeServer '{PipeName}' reached max instances ({Max}); waiting for a client slot to free.", _pipeName, MaxNumberOfServerInstances);
            return;
        }

        try
        {
            var server = new InternalPipeServer(
                _pipeName,
                MaxNumberOfServerInstances,
                _logFactory.CreateLogger<InternalPipeServer>());

            _servers[server.Id] = server;
            server.ClientConnectedEvent += ClientConnectedHandler;
            server.ClientDisconnectedEvent += ClientDisconnectedHandler;
            server.MessageReceivedEvent += MessageReceivedHandler;
            server.WaitFailedEvent += WaitFailedHandler;

            Interlocked.Increment(ref _waitingListeners);
            server.Start();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to create named pipe server listener instance for '{PipeName}'.", _pipeName);
        }
    }

    public Task<TaskResult> SendMessage(string message, string clientID)
    {
        if (string.IsNullOrWhiteSpace(clientID) || !_servers.TryGetValue(clientID, out var server) || !server.IsConnected)
        {
            return Task.FromResult(new TaskResult
            {
                IsSuccess = false,
                ErrorMessage = $"Pipe client '{clientID}' is not connected."
            });
        }

        return server.SendMessage(message);
    }

    public async Task<TaskResult> SendMessage(string message)
    {
        var connected = _servers.Values.Where(s => s.IsConnected).ToList();
        if (connected.Count == 0)
        {
            return new TaskResult { IsSuccess = false, ErrorMessage = "No connected pipe clients." };
        }

        var tasks = connected.Select(s => s.SendMessage(message)).ToArray();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);

        var failed = results.FirstOrDefault(r => !r.IsSuccess);
        return failed ?? new TaskResult { IsSuccess = true };
    }

    private void StopNamedPipeServer(string id)
    {
        if (_servers.TryRemove(id, out var server))
        {
            UnregisterFromServerEvents(server);
            server.Dispose();
        }
    }

    private void UnregisterFromServerEvents(InternalPipeServer server)
    {
        server.ClientConnectedEvent -= ClientConnectedHandler;
        server.ClientDisconnectedEvent -= ClientDisconnectedHandler;
        server.MessageReceivedEvent -= MessageReceivedHandler;
        server.WaitFailedEvent -= WaitFailedHandler;
    }

    private void WaitFailedHandler(object? sender, string id)
    {
        Interlocked.Decrement(ref _waitingListeners);
        StopNamedPipeServer(id);
        if (!_stopped && !_disposed && Volatile.Read(ref _waitingListeners) <= 0)
            StartNamedPipeServer();
    }

    private void ClientConnectedHandler(object? sender, ClientConnectedEventArgs eventArgs)
    {
        Interlocked.Decrement(ref _waitingListeners);
        // Prepare a new listener immediately for the next concurrent client
        StartNamedPipeServer();
        ClientConnectedEvent.SafeInvoke(this, eventArgs);
    }

    private void ClientDisconnectedHandler(object? sender, ClientDisconnectedEventArgs eventArgs)
    {
        StopNamedPipeServer(eventArgs.ClientId);
        // If we were previously at MaxNumberOfServerInstances with 0 listeners, spawn one now
        if (!_stopped && !_disposed && Volatile.Read(ref _waitingListeners) <= 0)
            StartNamedPipeServer();
        ClientDisconnectedEvent.SafeInvoke(this, eventArgs);
    }

    private void MessageReceivedHandler(object? sender, MessageReceivedEventArgs eventArgs) =>
        MessageReceivedEvent.SafeInvoke(this, eventArgs);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        GC.SuppressFinalize(this);
    }
}
