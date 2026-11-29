// ============================================================================
// File: InternalPipeServer.cs
// Role: Wraps a single Windows NamedPipeServerStream to serve one pipe client.
//
// How Named Pipes IPC works in this solution:
//   DataGathering.CoreService uses PipeServer to accept multiple desktop
//   clients at once. Under the hood, each client gets its own dedicated
//   InternalPipeServer instance. It sets Windows security permissions so
//   both background services and interactive desktop apps (WPF) can connect,
//   waits asynchronously for a client, reads incoming UTF-8 messages using
//   Windows Message-mode framing (IsMessageComplete tells us when a whole
//   message has arrived, even if it spans multiple 64 KB chunks), and
//   serializes outgoing writes with a SemaphoreSlim so concurrent messages
//   never interleave.
// ============================================================================

using Microsoft.Extensions.Logging;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace DataGathering.Pipes;

/// <summary>
/// Manages one individual <see cref="NamedPipeServerStream"/> connection for a single client.
/// Marked <c>internal</c> so only classes inside the <c>DataGathering.Pipes</c> assembly
/// (specifically <see cref="PipeServer"/>) can create and manage it directly.
/// </summary>
internal class InternalPipeServer : IPipeServer, IDisposable
{
    /// <summary>Logger for recording connection, read, and write errors for this pipe instance.</summary>
    private readonly ILogger<InternalPipeServer> _logger;

    /// <summary>
    /// Unique identifier generated for this server instance (and therefore for the client
    /// that connects to it). <c>readonly</c> ensures the ID never changes after construction.
    /// </summary>
    public readonly string Id;

    /// <summary>
    /// Size in bytes (64 KB) of each chunk buffer used when reading from or writing to the OS pipe.
    /// </summary>
    private const int BufferSize = 65536;

    /// <summary>The underlying Windows OS Named Pipe stream handling raw I/O for one client.</summary>
    private readonly NamedPipeServerStream _pipeServer;

    /// <summary>
    /// Synchronization lock (<c>lock</c> target) used to coordinate connection/stop state transitions
    /// safely across threads.
    /// </summary>
    private readonly object _lockingObject = new();

    /// <summary>
    /// Async-friendly mutual-exclusion lock (<see cref="SemaphoreSlim"/> initialized to count 1, max 1)
    /// ensuring only one <see cref="SendMessage"/> write runs on the pipe at a time.
    /// Unlike C# <c>lock</c>, <see cref="SemaphoreSlim.WaitAsync()"/> can be used with <c>await</c>.
    /// </summary>
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    /// <summary>
    /// Indicates whether this instance is shutting down or has disconnected.
    /// <c>volatile</c> guarantees every thread reads the freshest value without stale CPU caching.
    /// </summary>
    private volatile bool _isStopping;

    /// <summary>Guard flag preventing <see cref="Dispose"/> from running twice.</summary>
    private bool _disposed;

    /// <summary>
    /// Creates a new Windows <see cref="NamedPipeServerStream"/> configured for bidirectional,
    /// asynchronous, message-framed communication, with security rules allowing both the
    /// background service and desktop UI users to connect.
    /// </summary>
    /// <param name="pipeName">The shared Windows Named Pipe name.</param>
    /// <param name="maxNumberOfServerInstances">Max concurrent pipe instances Windows should permit.</param>
    /// <param name="logger">Logger for this specific server instance.</param>
    public InternalPipeServer(string pipeName, int maxNumberOfServerInstances, ILogger<InternalPipeServer> logger)
    {
        _logger = logger;

        // Build Windows access control rules (ACLs) for the Named Pipe so an elevated/LocalSystem
        // background service and a normal user's WPF desktop app can both read and write to it.
        var pipeSecurity = new PipeSecurity();

        // Allow Everyone (WorldSid) to read/write and create client connections.
        pipeSecurity.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance,
            AccessControlType.Allow));

        // Allow LocalSystem (Windows Service account) full administrative control over the pipe.
        pipeSecurity.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        // Allow interactively logged-in desktop users (such as the WPF UI) to read and write.
        pipeSecurity.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.InteractiveSid, null),
            PipeAccessRights.ReadWrite,
            AccessControlType.Allow));

        // Create the OS pipe stream in Message mode (preserves message boundaries) and Asynchronous mode
        // so reads and writes do not block thread-pool threads.
        _pipeServer = NamedPipeServerStreamConstructors.New(
            pipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances,
            PipeTransmissionMode.Message,
            PipeOptions.Asynchronous,
            BufferSize,
            BufferSize,
            pipeSecurity);

        // Assign a fresh GUID string so PipeServer can uniquely address this client connection.
        Id = Guid.NewGuid().ToString();
    }

    /// <summary>
    /// Holds per-message read state while assembling a possibly multi-chunk message from the pipe.
    /// <c>sealed</c> prevents inheritance, which enables slight runtime optimizations.
    /// </summary>
    private sealed class ReadState
    {
        /// <summary>Temporary 64 KB byte array receiving the latest chunk from the OS pipe.</summary>
        public readonly byte[] Buffer = new byte[BufferSize];

        /// <summary>In-memory stream that collects chunks until the entire message has arrived.</summary>
        public readonly MemoryStream Accumulator = new();
    }

    /// <summary>
    /// Gets whether this pipe instance is currently connected and healthy (not stopping or disposed).
    /// </summary>
    public bool IsConnected => !_isStopping && !_disposed && _pipeServer.IsConnected;

    /// <summary>
    /// Asynchronously encodes <paramref name="message"/> as UTF-8 bytes and writes it to the connected client.
    /// Marked <c>async</c> so it can <c>await</c> the write lock and pipe stream I/O without blocking threads.
    /// </summary>
    /// <param name="message">The text message (usually serialized JSON) to send.</param>
    /// <returns>A <see cref="Task{TResult}"/> resolving to a <see cref="TaskResult"/> indicating success or failure.</returns>
    public async Task<TaskResult> SendMessage(string message)
    {
        // Fast guard check before waiting on the semaphore.
        if (!IsConnected)
            return new TaskResult { IsSuccess = false, ErrorMessage = "Pipe is not connected." };

        // Acquire the async write lock so two callers cannot write overlapping bytes at the same time.
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            // Re-check connection state after acquiring the lock, in case the client disconnected while waiting.
            if (!IsConnected)
                return new TaskResult { IsSuccess = false, ErrorMessage = "Pipe is not connected." };

            // Convert the C# string into UTF-8 bytes, write them to the pipe, and flush to push to the client.
            byte[] buffer = Encoding.UTF8.GetBytes(message);
            await _pipeServer.WriteAsync(buffer).ConfigureAwait(false);
            await _pipeServer.FlushAsync().ConfigureAwait(false);
            return new TaskResult { IsSuccess = true };
        }
        catch (Exception ex)
        {
            // Writing failed (likely the client closed); log a warning, tear down this pipe, and report failure.
            _logger.LogWarning(ex, "Error writing to pipe client {ClientId}; closing broken connection.", Id);
            HandleDisconnect();
            return new TaskResult { IsSuccess = false, ErrorMessage = ex.Message };
        }
        finally
        {
            // Always release the write lock in finally unless the semaphore has already been disposed.
            if (!_disposed)
            {
                try { _writeLock.Release(); } catch (ObjectDisposedException) { }
            }
        }
    }

    /// <summary>Raised when a client connects to this pipe instance.</summary>
    public event EventHandler<ClientConnectedEventArgs>? ClientConnectedEvent;

    /// <summary>Raised when the connected client disconnects or the pipe breaks.</summary>
    public event EventHandler<ClientDisconnectedEventArgs>? ClientDisconnectedEvent;

    /// <summary>Raised when a complete UTF-8 message has been received from the client.</summary>
    public event EventHandler<MessageReceivedEventArgs>? MessageReceivedEvent;

    /// <summary>
    /// Raised if waiting for a client connection fails before a client ever connects,
    /// telling <see cref="PipeServer"/> to recycle this listener.
    /// </summary>
    public event EventHandler<string>? WaitFailedEvent;

    /// <summary>Gets the unique identifier for this server instance.</summary>
    public string ServerId => Id;

    /// <summary>
    /// Begins asynchronously waiting for a client to connect to this pipe instance.
    /// </summary>
    public void Start()
    {
        try
        {
            // Register an asynchronous callback that Windows invokes when a client connects.
            _pipeServer.BeginWaitForConnection(WaitForConnectionCallBack, null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start waiting for pipe connection.");
            throw;
        }
    }

    /// <summary>
    /// Stops listening or serving the client, disconnects the pipe if connected, and closes OS handles.
    /// </summary>
    public void Stop()
    {
        // Use a lock so only the first caller triggers shutdown (_isStopping acts as a one-way latch).
        lock (_lockingObject)
        {
            if (_isStopping) return;
            _isStopping = true;
        }

        try
        {
            // Politely disconnect the server side if a client is currently attached.
            if (_pipeServer.IsConnected)
                _pipeServer.Disconnect();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Ignoring disconnect error while stopping pipe {ClientId}.", Id);
        }
        finally
        {
            // Close and dispose the underlying pipe stream, ignoring errors if already closed.
            try { _pipeServer.Close(); } catch { }
            try { _pipeServer.Dispose(); } catch { }
        }
    }

    /// <summary>
    /// Starts an asynchronous read operation on the pipe to receive the next chunk of data.
    /// </summary>
    /// <param name="state">The <see cref="ReadState"/> holding the chunk buffer and message accumulator.</param>
    private void BeginRead(ReadState state)
    {
        // Do not schedule new reads if we are shutting down or disposed.
        if (_isStopping || _disposed) return;

        try
        {
            // Ask Windows to fill state.Buffer asynchronously and call EndReadCallBack when bytes arrive.
            _pipeServer.BeginRead(state.Buffer, 0, state.Buffer.Length, EndReadCallBack, state);
        }
        catch (ObjectDisposedException) { }
        catch (IOException)
        {
            // An IOException during BeginRead means the pipe broke; handle the disconnect cleanly.
            HandleDisconnect();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error beginning read on pipe {ClientId}.", Id);
            HandleDisconnect();
        }
    }

    /// <summary>
    /// Callback invoked by Windows when an incoming client finishes connecting (or fails during handshake).
    /// </summary>
    /// <param name="result">Async result handle passed back to <see cref="NamedPipeServerStream.EndWaitForConnection"/>.</param>
    private void WaitForConnectionCallBack(IAsyncResult result)
    {
        // Quick exit if the server was already stopped before the callback ran.
        if (_isStopping) return;

        lock (_lockingObject)
        {
            // Re-check inside the lock to avoid racing with Stop().
            if (_isStopping) return;
            try
            {
                // Complete the asynchronous wait; throws if the pipe was closed or handshake failed.
                _pipeServer.EndWaitForConnection(result);
            }
            catch (ObjectDisposedException) { return; }
            catch (IOException ex)
            {
                // Client probed and dropped mid-handshake; mark stopped and ask PipeServer to replace this listener.
                _logger.LogDebug(ex, "Transient handshake IO error on pipe listener {ClientId}; recycling listener.", Id);
                _isStopping = true;
                WaitFailedEvent?.Invoke(this, Id);
                return;
            }
            catch (Exception ex)
            {
                // Unexpected error while accepting the client; recycle this listener as well.
                _logger.LogError(ex, "Error completing pipe connection for {ClientId}; recycling listener.", Id);
                _isStopping = true;
                WaitFailedEvent?.Invoke(this, Id);
                return;
            }
        }

        // Notify subscribers that the client is connected, then start reading messages from it.
        OnConnected();
        BeginRead(new ReadState());
    }

    /// <summary>
    /// Callback invoked by Windows whenever <see cref="BeginRead"/> finishes reading a chunk (or detects EOF).
    /// </summary>
    /// <param name="result">Async result handle containing the <see cref="ReadState"/> in <c>AsyncState</c>.</param>
    private void EndReadCallBack(IAsyncResult result)
    {
        // Ignore callbacks arriving after shutdown started.
        if (_isStopping) return;

        int readBytes;
        try
        {
            // Retrieve the number of bytes actually read into state.Buffer.
            readBytes = _pipeServer.EndRead(result);
        }
        catch (ObjectDisposedException) { return; }
        catch (IOException)
        {
            // Pipe closed or reset by the client.
            HandleDisconnect();
            return;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error ending read on pipe {ClientId}.", Id);
            HandleDisconnect();
            return;
        }

        if (readBytes > 0)
        {
            // Retrieve the ReadState passed to BeginRead and append the newly arrived chunk to Accumulator.
            var state = (ReadState)result.AsyncState!;
            state.Accumulator.Write(state.Buffer, 0, readBytes);

            bool complete;
            try
            {
                // In Message transmission mode, Windows tells us whether the entire message has been received.
                complete = _pipeServer.IsMessageComplete;
            }
            catch
            {
                // Querying IsMessageComplete failed (pipe broken); treat as disconnect.
                HandleDisconnect();
                return;
            }

            if (!complete)
            {
                // Message is larger than 64 KB and still arriving; keep reading into the same ReadState.
                BeginRead(state);
            }
            else
            {
                // Entire message arrived: decode accumulated UTF-8 bytes, trim trailing null chars, and free accumulator.
                string message = Encoding.UTF8.GetString(state.Accumulator.GetBuffer(), 0, (int)state.Accumulator.Length)
                    .TrimEnd('\0');
                state.Accumulator.Dispose();

                // Deliver the complete message to subscribers, then start waiting for the next message.
                OnMessageReceived(message);
                BeginRead(new ReadState());
            }
        }
        else
        {
            // Reading 0 bytes signals end-of-stream (the client closed its end of the pipe).
            if (result.AsyncState is ReadState state)
                state.Accumulator.Dispose();
            HandleDisconnect();
        }
    }

    /// <summary>
    /// Safely transitions this pipe instance into a disconnected state once, raises
    /// <see cref="ClientDisconnectedEvent"/>, and disposes the OS pipe stream.
    /// </summary>
    private void HandleDisconnect()
    {
        bool shouldNotify = false;
        lock (_lockingObject)
        {
            // Ensure only the very first caller sets _isStopping and notifies listeners.
            if (!_isStopping)
            {
                _isStopping = true;
                shouldNotify = true;
            }
        }

        if (shouldNotify)
        {
            // Inform PipeServer that this client left, then close and dispose the OS pipe handle.
            OnDisconnected();
            try { _pipeServer.Close(); } catch { }
            try { _pipeServer.Dispose(); } catch { }
        }
    }

    /// <summary>Helper that raises <see cref="MessageReceivedEvent"/> with this instance's <see cref="Id"/> and message text.</summary>
    /// <param name="message">The complete UTF-8 message received from the client.</param>
    private void OnMessageReceived(string message) =>
        MessageReceivedEvent?.Invoke(this, new MessageReceivedEventArgs { ClientID = Id, Message = message });

    /// <summary>Helper that raises <see cref="ClientConnectedEvent"/> when the client handshake completes.</summary>
    private void OnConnected() =>
        ClientConnectedEvent?.Invoke(this, new ClientConnectedEventArgs { ClientId = Id });

    /// <summary>Helper that raises <see cref="ClientDisconnectedEvent"/> when the client disconnects.</summary>
    private void OnDisconnected() =>
        ClientDisconnectedEvent?.Invoke(this, new ClientDisconnectedEventArgs { ClientId = Id });

    /// <summary>
    /// Disposes the pipe stream and write semaphore. Part of the <see cref="IDisposable"/> contract.
    /// </summary>
    public void Dispose()
    {
        // Guard clause to make multiple Dispose() calls safe.
        if (_disposed) return;
        _disposed = true;
        Stop();
        _writeLock.Dispose();
        GC.SuppressFinalize(this);
    }
}
