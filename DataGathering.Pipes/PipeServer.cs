using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.ComponentModel;

namespace DataGathering.Pipes;

public class PipeServer : IPipeServer, IDisposable
{
    private const int MaxNumberOfServerInstances = 16;
    private readonly string _pipeName;
    private readonly SynchronizationContext _synchronizationContext;
    private readonly IDictionary<string, IPipeServer> _servers;
    private readonly ILogger<PipeServer> _logger;
    private readonly ILoggerFactory _logFactory;

    public PipeServer(string serverName, ILogger<PipeServer> logger, ILoggerFactory loggerFactory)
    {
        _logFactory = loggerFactory;
        _logger = logger;
        _pipeName = serverName;
        _synchronizationContext = AsyncOperationManager.SynchronizationContext;
        _servers = new ConcurrentDictionary<string, IPipeServer>();
    }

    public event EventHandler<MessageReceivedEventArgs>? MessageReceivedEvent;

    public event EventHandler<ClientConnectedEventArgs>? ClientConnectedEvent;

    public event EventHandler<ClientDisconnectedEventArgs>? ClientDisconnectedEvent;

    public string ServerId => _pipeName;

    public void Start() => StartNamedPipeServer();

    public void Stop()
    {
        foreach (var server in _servers.Values)
        {
            try
            {
                UnregisterFromServerEvents(server);
                server.Stop();
            }
            catch (Exception ex)
            {
                _logger.LogError("Failed to stop server:" + ex.Message);
            }
        }

        _servers.Clear();
    }

    /// <summary>
    /// Starts a new NamedPipeServerStream that waits for connection
    /// </summary>
    private void StartNamedPipeServer()
    {
        var server = new InternalPipeServer
            (
            _pipeName,
            MaxNumberOfServerInstances,
            _logFactory.CreateLogger<InternalPipeServer>()
            );
        _servers[server.Id] = server;
        server.ClientConnectedEvent += ClientConnectedHandler;
        server.ClientDisconnectedEvent += ClientDisconnectedHandler;
        server.MessageReceivedEvent += MessageReceivedHandler;

        server.Start();
    }


    public Task<TaskResult> SendMessage(string message, string clientID)
    {
        return _servers[clientID].SendMessage(message);
    }

    public Task<TaskResult> SendMessage(string message)
    {
        Task<TaskResult>? result = null;
        foreach (var item in _servers.Values)
        {
            try
            {
                result = item.SendMessage(message);

            }
            catch (Exception ex)
            {
                _logger.LogError("Failed to send message:" + ex.Message);
            }
        }
        if (result is null)
        {
            _logger.LogError("No server found to send message");
            result = Task.FromResult(new TaskResult { IsSuccess = false, ErrorMessage = "No server found to send message" });
        }
        return result;
    }

    /// <summary>
    /// Stops the server that belongs to the given id
    /// </summary>
    /// <param name="id">Server ID</param>
    private void StopNamedPipeServer(string id)
    {
        UnregisterFromServerEvents(_servers[id]);
        _servers[id].Stop();
        _servers.Remove(id);
    }

    /// <summary>
    /// Unregisters from the given server's events
    /// </summary>
    /// <param name="server">Server</param>
    private void UnregisterFromServerEvents(IPipeServer server)
    {
        server.ClientConnectedEvent -= ClientConnectedHandler;
        server.ClientDisconnectedEvent -= ClientDisconnectedHandler;
        server.MessageReceivedEvent -= MessageReceivedHandler;
    }

    /// <summary>
    /// Fires MessageReceivedEvent in the current thread
    /// </summary>
    /// <param name="eventArgs">Message event Args</param>
    private void OnMessageReceived(MessageReceivedEventArgs eventArgs)
    {
        _synchronizationContext.Post(e => MessageReceivedEvent.SafeInvoke(this, (MessageReceivedEventArgs)e), eventArgs);
    }

    /// <summary>
    /// Fires ClientConnectedEvent in the current thread
    /// </summary>
    /// <param name="eventArgs">Client connected event Args</param>
    private void OnClientConnected(ClientConnectedEventArgs eventArgs)
    {
        _synchronizationContext.Post(e => ClientConnectedEvent.SafeInvoke(this, (ClientConnectedEventArgs)e), eventArgs);
    }

    /// <summary>
    /// Fires ClientDisconnectedEvent in the current thread
    /// </summary>
    /// <param name="eventArgs">Client disconnected event Args</param>
    private void OnClientDisconnected(ClientDisconnectedEventArgs eventArgs)
    {
        _synchronizationContext.Post(e => ClientDisconnectedEvent.SafeInvoke(this, (ClientDisconnectedEventArgs)e), eventArgs);
    }

    /// <summary>
    /// Handles a client connection. Fires the relevant event and prepares for new connection.
    /// </summary>
    /// <param name="sender">Event sender</param>
    /// <param name="eventArgs">Client connected event Args</param>
    private void ClientConnectedHandler(object sender, ClientConnectedEventArgs eventArgs)
    {
        OnClientConnected(eventArgs);
        // Create a additional server as a preparation for new connection
        StartNamedPipeServer();
    }

    /// <summary>
    /// Hanldes a client disconnection. Fires the relevant event ans removes its server from the pool
    /// </summary>
    /// <param name="sender">Event sender</param>
    /// <param name="eventArgs">Client disconnected event Args</param>
    private void ClientDisconnectedHandler(object sender, ClientDisconnectedEventArgs eventArgs)
    {
        OnClientDisconnected(eventArgs);
        StopNamedPipeServer(eventArgs.ClientId);
    }

    /// <summary>
    /// Handles a message that is received from the client. Fires the relevant event.
    /// </summary>
    /// <param name="sender">Event sender</param>
    /// <param name="eventArgs">Message received event Args</param>
    private void MessageReceivedHandler(object sender, MessageReceivedEventArgs eventArgs)
        => OnMessageReceived(eventArgs);

    public void Dispose()
    {
        try
        {
            foreach (var ser in _servers.Values)
            {
                ser.ClientConnectedEvent -= ClientConnectedHandler;
                ser.ClientDisconnectedEvent -= ClientDisconnectedHandler;
                ser.MessageReceivedEvent -= MessageReceivedHandler;
                ser.Stop();
                ser.Dispose();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError("Failed to dispose server:" + ex.Message);
        }
        finally
        {
            GC.SuppressFinalize(this);
        }
    }
}
