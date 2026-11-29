// ============================================================================
// File: PipeServer.cs
// Role: High-level multi-client Named Pipe server manager used by CoreService.
//
// How Named Pipes IPC works in this solution:
//   DataGathering.CoreService runs in the background and needs to talk to one
//   or more desktop clients (such as DataGathering.WPF or diagnostic tools).
//   In Windows, a single NamedPipeServerStream can only serve ONE client at a
//   time. To support up to 32 simultaneous clients on the same pipe name,
//   PipeServer acts as a manager: it always keeps at least one InternalPipeServer
//   listening for the next incoming client, spawns a replacement listener as
//   soon as a client connects, and tracks all active clients in a thread-safe
//   dictionary so CoreService can reply to one client or broadcast to all.
// ============================================================================

using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace DataGathering.Pipes;

/// <summary>
/// Manages a pool of <see cref="InternalPipeServer"/> instances on a shared Windows Named Pipe name
/// so multiple clients (for example, multiple WPF windows or tools) can connect concurrently.
/// Implements <see cref="IPipeServer"/> and <see cref="IDisposable"/>.
/// </summary>
public class PipeServer : IPipeServer, IDisposable
{
    /// <summary>
    /// Maximum number of concurrent Named Pipe instances Windows will allow for this pipe name.
    /// <c>const</c> means this value is fixed at compile time.
    /// </summary>
    private const int MaxNumberOfServerInstances = 32;

    /// <summary>
    /// The shared Windows Named Pipe name that clients connect to (e.g., "DataGathering.Pipe").
    /// <c>readonly</c> means this field can only be assigned during construction.
    /// </summary>
    private readonly string _pipeName;

    /// <summary>
    /// Thread-safe dictionary mapping each <see cref="InternalPipeServer"/>'s unique ID
    /// to its server instance. <see cref="ConcurrentDictionary{TKey, TValue}"/> allows
    /// multiple background threads to add, look up, and remove clients safely without manual locks.
    /// </summary>
    private readonly ConcurrentDictionary<string, InternalPipeServer> _servers = new();

    /// <summary>Logger for recording server lifecycle events and errors.</summary>
    private readonly ILogger<PipeServer> _logger;

    /// <summary>Factory used to create dedicated loggers for each spawned <see cref="InternalPipeServer"/>.</summary>
    private readonly ILoggerFactory _logFactory;

    /// <summary>
    /// Tracks how many pipe instances are currently waiting (listening) for a new client to connect.
    /// Updated atomically with <see cref="Interlocked"/> so background threads never lose a count.
    /// </summary>
    private int _waitingListeners;

    /// <summary>
    /// Flag indicating whether <see cref="Stop"/> was called.
    /// <c>volatile</c> tells the CPU/compiler not to cache this value in a thread-local register
    /// so all threads immediately see when the server stops.
    /// </summary>
    private volatile bool _stopped;

    /// <summary>Guard flag preventing <see cref="Dispose"/> from running cleanup twice.</summary>
    private bool _disposed;

    /// <summary>
    /// Initializes a new <see cref="PipeServer"/> configured to listen on <paramref name="serverName"/>.
    /// </summary>
    /// <param name="serverName">The Windows Named Pipe name clients will connect to.</param>
    /// <param name="logger">Logger for this manager class.</param>
    /// <param name="loggerFactory">Factory used to create loggers for child <see cref="InternalPipeServer"/> instances.</param>
    public PipeServer(string serverName, ILogger<PipeServer> logger, ILoggerFactory loggerFactory)
    {
        // Save dependencies and the target pipe name for creating listeners when Start() is called.
        _logFactory = loggerFactory;
        _logger = logger;
        _pipeName = serverName;
    }

    /// <summary>
    /// Raised whenever any connected client sends a complete message over the pipe.
    /// The <c>?</c> makes the event nullable, meaning it is valid for zero handlers to be attached.
    /// </summary>
    public event EventHandler<MessageReceivedEventArgs>? MessageReceivedEvent;

    /// <summary>
    /// Raised whenever a new client finishes connecting to one of the pipe server instances.
    /// </summary>
    public event EventHandler<ClientConnectedEventArgs>? ClientConnectedEvent;

    /// <summary>
    /// Raised whenever a connected client closes or loses its pipe connection.
    /// </summary>
    public event EventHandler<ClientDisconnectedEventArgs>? ClientDisconnectedEvent;

    /// <summary>
    /// Gets the Named Pipe name for this server.
    /// The <c>=&gt;</c> arrow creates a concise read-only property returning <c>_pipeName</c>.
    /// </summary>
    public string ServerId => _pipeName;

    /// <summary>
    /// Gets the current number of actively connected pipe clients.
    /// Uses LINQ (<c>.Count(s =&gt; s.IsConnected)</c>) with a lambda expression (<c>=&gt;</c>)
    /// that tests each server instance to see if it is currently connected.
    /// </summary>
    public int ConnectedClientCount => _servers.Values.Count(s => s.IsConnected);

    /// <summary>
    /// Returns a snapshot list containing the unique IDs of all currently connected clients.
    /// <see cref="IReadOnlyCollection{T}"/> lets callers iterate and count the IDs without modifying the list.
    /// </summary>
    /// <returns>A read-only collection of connected client ID strings.</returns>
    public IReadOnlyCollection<string> GetConnectedClientIds() =>
        // Filter dictionary entries to connected servers, project each key (client ID), and materialize a List.
        _servers.Where(kv => kv.Value.IsConnected).Select(kv => kv.Key).ToList();

    /// <summary>
    /// Starts the pipe server by launching the first waiting listener instance.
    /// </summary>
    public void Start()
    {
        // Clear the stopped flag and spin up the initial listener so clients can begin connecting.
        _stopped = false;
        StartNamedPipeServer();
    }

    /// <summary>
    /// Stops all listening and connected pipe instances and clears the active client pool.
    /// </summary>
    public void Stop()
    {
        // Mark the server as stopped so callbacks know not to spawn new listeners.
        _stopped = true;

        // Snapshot _servers into an array so we can safely remove and dispose items while iterating.
        foreach (var kv in _servers.ToArray())
        {
            // Atomically remove each server instance from the dictionary.
            if (_servers.TryRemove(kv.Key, out var server))
            {
                try
                {
                    // Detach event handlers first to avoid callbacks during teardown, then dispose the pipe.
                    UnregisterFromServerEvents(server);
                    server.Dispose();
                }
                catch (Exception ex)
                {
                    // Log teardown failures for this instance and continue stopping the rest.
                    _logger.LogError(ex, "Failed to stop pipe server instance {ClientId}.", kv.Key);
                }
            }
        }
    }

    /// <summary>
    /// Creates and starts one new <see cref="InternalPipeServer"/> listener so another client can connect.
    /// </summary>
    private void StartNamedPipeServer()
    {
        // Guard clause: do nothing if the server is stopping or has already been disposed.
        if (_stopped || _disposed) return;

        // Avoid exceeding MaxNumberOfServerInstances concurrently
        if (_servers.Count >= MaxNumberOfServerInstances)
        {
            // All 32 OS slots are currently occupied; wait until a client disconnects before adding another listener.
            _logger.LogWarning("PipeServer '{PipeName}' reached max instances ({Max}); waiting for a client slot to free.", _pipeName, MaxNumberOfServerInstances);
            return;
        }

        try
        {
            // Create a fresh single-client pipe instance and register it in the active dictionary.
            var server = new InternalPipeServer(
                _pipeName,
                MaxNumberOfServerInstances,
                _logFactory.CreateLogger<InternalPipeServer>());

            _servers[server.Id] = server;

            // Hook up lifecycle and message events so PipeServer can coordinate listeners and forward events.
            server.ClientConnectedEvent += ClientConnectedHandler;
            server.ClientDisconnectedEvent += ClientDisconnectedHandler;
            server.MessageReceivedEvent += MessageReceivedHandler;
            server.WaitFailedEvent += WaitFailedHandler;

            // Atomically increment the waiting listener count, then start waiting for an incoming client.
            Interlocked.Increment(ref _waitingListeners);
            server.Start();
        }
        catch (Exception ex)
        {
            // Log if Windows refused to create a new pipe instance (e.g., transient OS resource issue).
            _logger.LogWarning(ex, "Failed to create named pipe server listener instance for '{PipeName}'.", _pipeName);
        }
    }

    /// <summary>
    /// Asynchronously sends a message to one specific connected client identified by <paramref name="clientID"/>.
    /// Used when replying directly to the WPF client that sent a request.
    /// </summary>
    /// <param name="message">The text payload (typically serialized JSON) to send.</param>
    /// <param name="clientID">The unique ID of the target client connection.</param>
    /// <returns>A <see cref="Task{TResult}"/> resolving to a <see cref="TaskResult"/> indicating delivery status.</returns>
    public Task<TaskResult> SendMessage(string message, string clientID)
    {
        // Guard clause: verify the client ID is non-empty, exists in our map, and is still connected.
        if (string.IsNullOrWhiteSpace(clientID) || !_servers.TryGetValue(clientID, out var server) || !server.IsConnected)
        {
            // Return an already-completed failed TaskResult without needing async/await overhead.
            return Task.FromResult(new TaskResult
            {
                IsSuccess = false,
                ErrorMessage = $"Pipe client '{clientID}' is not connected."
            });
        }

        // Delegate the actual asynchronous pipe write to that client's InternalPipeServer.
        return server.SendMessage(message);
    }

    /// <summary>
    /// Asynchronously broadcasts a message to ALL currently connected pipe clients in parallel.
    /// Marked <c>async</c> so it can <c>await Task.WhenAll(...)</c> until every client write finishes.
    /// </summary>
    /// <param name="message">The text payload (typically serialized JSON) to broadcast.</param>
    /// <returns>
    /// A <see cref="Task{TResult}"/> resolving to a <see cref="TaskResult"/>: succeeds if every
    /// connected client received the message, or returns the first failure encountered.
    /// </returns>
    public async Task<TaskResult> SendMessage(string message)
    {
        // Take a snapshot list of all servers that currently have an active client connection.
        var connected = _servers.Values.Where(s => s.IsConnected).ToList();
        if (connected.Count == 0)
        {
            // No clients are connected right now; return a failed TaskResult immediately.
            return new TaskResult { IsSuccess = false, ErrorMessage = "No connected pipe clients." };
        }

        // Start sending to all connected clients simultaneously and await all results.
        // ConfigureAwait(false) tells the runtime it does not need to resume on the original context.
        var tasks = connected.Select(s => s.SendMessage(message)).ToArray();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);

        // Return the first failed TaskResult if any write failed, or a new success result (?? null-coalescing operator).
        var failed = results.FirstOrDefault(r => !r.IsSuccess);
        return failed ?? new TaskResult { IsSuccess = true };
    }

    /// <summary>
    /// Removes a specific <see cref="InternalPipeServer"/> from the active dictionary and disposes it.
    /// </summary>
    /// <param name="id">The unique ID of the server instance to clean up.</param>
    private void StopNamedPipeServer(string id)
    {
        // Try to remove the instance; if found, detach its events and dispose its pipe handle.
        if (_servers.TryRemove(id, out var server))
        {
            UnregisterFromServerEvents(server);
            server.Dispose();
        }
    }

    /// <summary>
    /// Unsubscribes all of <see cref="PipeServer"/>'s event handlers from an <see cref="InternalPipeServer"/>
    /// to prevent memory leaks and callbacks on disposed instances.
    /// </summary>
    /// <param name="server">The internal pipe instance whose events should be detached.</param>
    private void UnregisterFromServerEvents(InternalPipeServer server)
    {
        // Detach each event handler using -= so the internal server no longer holds a reference to PipeServer.
        server.ClientConnectedEvent -= ClientConnectedHandler;
        server.ClientDisconnectedEvent -= ClientDisconnectedHandler;
        server.MessageReceivedEvent -= MessageReceivedHandler;
        server.WaitFailedEvent -= WaitFailedHandler;
    }

    /// <summary>
    /// Called when a listening <see cref="InternalPipeServer"/> encounters an error while waiting for a client.
    /// Recycles the failed listener and starts a replacement if needed.
    /// </summary>
    /// <param name="sender">The <see cref="InternalPipeServer"/> that failed while waiting.</param>
    /// <param name="id">The unique ID of the failed server instance.</param>
    private void WaitFailedHandler(object? sender, string id)
    {
        // Decrement waiting count, dispose the broken listener, and start a fresh listener if none remain.
        Interlocked.Decrement(ref _waitingListeners);
        StopNamedPipeServer(id);
        if (!_stopped && !_disposed && Volatile.Read(ref _waitingListeners) <= 0)
            StartNamedPipeServer();
    }

    /// <summary>
    /// Called when a client successfully connects to a waiting <see cref="InternalPipeServer"/>.
    /// Immediately spawns a new waiting listener for future clients, then notifies external subscribers.
    /// </summary>
    /// <param name="sender">The <see cref="InternalPipeServer"/> that accepted the connection.</param>
    /// <param name="eventArgs">Details containing the newly connected client's ID.</param>
    private void ClientConnectedHandler(object? sender, ClientConnectedEventArgs eventArgs)
    {
        // That instance is no longer waiting (it is now serving a client), so decrement _waitingListeners.
        Interlocked.Decrement(ref _waitingListeners);
        // Prepare a new listener immediately for the next concurrent client
        StartNamedPipeServer();
        // Safely notify any subscribers (e.g., CoreService) that a new client connected.
        ClientConnectedEvent.SafeInvoke(this, eventArgs);
    }

    /// <summary>
    /// Called when a client disconnects from an <see cref="InternalPipeServer"/>.
    /// Cleans up the closed instance, ensures a listener is still active, and notifies subscribers.
    /// </summary>
    /// <param name="sender">The <see cref="InternalPipeServer"/> whose client disconnected.</param>
    /// <param name="eventArgs">Details containing the disconnected client's ID.</param>
    private void ClientDisconnectedHandler(object? sender, ClientDisconnectedEventArgs eventArgs)
    {
        // Remove and dispose the finished pipe instance for this client.
        StopNamedPipeServer(eventArgs.ClientId);
        // If we were previously at MaxNumberOfServerInstances with 0 listeners, spawn one now
        if (!_stopped && !_disposed && Volatile.Read(ref _waitingListeners) <= 0)
            StartNamedPipeServer();
        // Safely notify subscribers that the client disconnected.
        ClientDisconnectedEvent.SafeInvoke(this, eventArgs);
    }

    /// <summary>
    /// Forwards incoming message events from any child <see cref="InternalPipeServer"/>
    /// up to subscribers of <see cref="MessageReceivedEvent"/>.
    /// </summary>
    /// <param name="sender">The child <see cref="InternalPipeServer"/> that received the message.</param>
    /// <param name="eventArgs">The received message and its sender client ID.</param>
    private void MessageReceivedHandler(object? sender, MessageReceivedEventArgs eventArgs) =>
        // Forward the event safely across threads using our extension method.
        MessageReceivedEvent.SafeInvoke(this, eventArgs);

    /// <summary>
    /// Releases all pipe resources held by this <see cref="PipeServer"/>.
    /// Part of the standard <see cref="IDisposable"/> pattern.
    /// </summary>
    public void Dispose()
    {
        // Guard clause so calling Dispose() multiple times is safe.
        if (_disposed) return;
        _disposed = true;
        // Shut down all active/listening pipe servers and tell the GC no finalizer needs to run.
        Stop();
        GC.SuppressFinalize(this);
    }
}
