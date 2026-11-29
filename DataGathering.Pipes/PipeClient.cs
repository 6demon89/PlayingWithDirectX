// ============================================================================
// File: PipeClient.cs
// Role: Low-level Windows Named Pipe client used by the WPF UI and tools.
//
// How Named Pipes IPC works in this solution:
//   DataGathering.CoreService runs as a background service hosting PipeServer.
//   DataGathering.WPF (and diagnostic CLI tools) use PipeClient to open a
//   two-way NamedPipeClientStream to that server on the local machine (".").
//   PipeClient supports both synchronous and async connection (with timeout and
//   CancellationToken), reconnects cleanly by tracking a connection "generation"
//   number (so stale callbacks from an old broken pipe never close a new one),
//   reads multi-chunk messages in Message mode, and uses SemaphoreSlim to make
//   concurrent writes safe.
// ============================================================================

using System.IO.Pipes;
using System.Text;

namespace DataGathering.Pipes;

/// <summary>
/// Connects as a client to a Windows Named Pipe server, sends UTF-8 messages,
/// and raises events when messages arrive or the connection drops.
/// Implements <see cref="IPipeClient"/> and <see cref="IDisposable"/>.
/// </summary>
public class PipeClient : IPipeClient, IDisposable
{
    /// <summary>Size in bytes (64 KB) of each chunk buffer used when reading from the pipe.</summary>
    private const int BufferSize = 65536;

    /// <summary>The Named Pipe name (on the local computer) to connect to.</summary>
    private readonly string _serverId;

    /// <summary>Lock object protecting changes to <c>_pipeClient</c>, <c>_stopping</c>, and <c>_connectionGeneration</c>.</summary>
    private readonly object _stateLock = new();

    /// <summary>
    /// Async mutual-exclusion lock (<see cref="SemaphoreSlim"/> with count 1) ensuring only one
    /// <see cref="SendMessage"/> call writes bytes into the pipe stream at a time.
    /// </summary>
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    /// <summary>
    /// Currently active Windows pipe stream, or <c>null</c> when disconnected.
    /// The <c>?</c> marks this as a nullable reference type.
    /// </summary>
    private NamedPipeClientStream? _pipeClient;

    /// <summary>
    /// Monotonically increasing counter incremented on every connect/stop attempt.
    /// Lets background read callbacks detect if they belong to an old, replaced connection.
    /// </summary>
    private long _connectionGeneration;

    /// <summary>
    /// Flag indicating this client is stopping or disconnected.
    /// <c>volatile</c> guarantees other threads see updates immediately.
    /// </summary>
    private volatile bool _stopping;

    /// <summary>Guard flag preventing <see cref="Dispose"/> from running cleanup twice.</summary>
    private bool _disposed;

    /// <summary>
    /// Raised whenever a complete UTF-8 message is received from the pipe server.
    /// Nullable (<c>?</c>) so callers do not have to attach a handler if they only send.
    /// </summary>
    public event EventHandler<MessageReceivedEventArgs>? MessageReceivedEvent;

    /// <summary>
    /// Raised once when an active connection drops unexpectedly (EOF or I/O error).
    /// </summary>
    public event EventHandler? DisconnectedEvent;

    /// <summary>
    /// Gets whether the client currently holds an open, connected pipe stream.
    /// </summary>
    public bool IsConnected
    {
        get
        {
            // Fast exit if the client is stopping or already disposed.
            if (_stopping || _disposed) return false;
            // Volatile.Read reads the latest _pipeClient reference safely without taking _stateLock.
            var pipe = Volatile.Read(ref _pipeClient);
            return pipe is not null && pipe.IsConnected;
        }
    }

    /// <summary>
    /// Initializes a new <see cref="PipeClient"/> targeting the specified Named Pipe name.
    /// Does not connect until <see cref="Start()"/> or <see cref="ConnectAsync"/> is called.
    /// </summary>
    /// <param name="serverId">The Named Pipe name hosted by the server (e.g., "DataGathering.Pipe").</param>
    public PipeClient(string serverId)
    {
        // Null-coalescing throw expression (??): fails fast with ArgumentNullException if serverId is null.
        _serverId = serverId ?? throw new ArgumentNullException(nameof(serverId));
    }

    /// <summary>
    /// Stores per-message read state for one asynchronous read loop on a specific pipe generation.
    /// <c>sealed</c> prevents subclassing.
    /// </summary>
    private sealed class ReadState
    {
        /// <summary>The exact pipe stream instance being read from.</summary>
        public readonly NamedPipeClientStream Pipe;

        /// <summary>The connection generation number active when this read began.</summary>
        public readonly long Generation;

        /// <summary>Temporary 64 KB buffer for each OS read chunk.</summary>
        public readonly byte[] Buffer = new byte[BufferSize];

        /// <summary>Collects chunks across multiple reads until the full message has arrived.</summary>
        public readonly MemoryStream Accumulator = new();

        /// <summary>Creates a new read state bound to <paramref name="pipe"/> and <paramref name="generation"/>.</summary>
        /// <param name="pipe">The connected <see cref="NamedPipeClientStream"/>.</param>
        /// <param name="generation">The generation counter for this connection attempt.</param>
        public ReadState(NamedPipeClientStream pipe, long generation)
        {
            Pipe = pipe;
            Generation = generation;
        }
    }

    /// <summary>
    /// Creates a brand-new <see cref="NamedPipeClientStream"/>, increments <see cref="_connectionGeneration"/>,
    /// and closes any leftover previous pipe stream.
    /// </summary>
    /// <param name="generation">
    /// Outputs (<c>out</c>) the new connection generation number assigned to the fresh stream.
    /// </param>
    /// <returns>A newly constructed, not-yet-connected <see cref="NamedPipeClientStream"/>.</returns>
    private NamedPipeClientStream CreateFreshPipe(out long generation)
    {
        NamedPipeClientStream? oldPipe;
        NamedPipeClientStream fresh;

        lock (_stateLock)
        {
            // Refuse to create a pipe if this PipeClient has already been disposed.
            ObjectDisposedException.ThrowIf(_disposed, this);
            // Save the old stream reference so we can dispose it outside the lock.
            oldPipe = _pipeClient;
            // "." means local machine; Asynchronous allows non-blocking I/O; Identification lets the server see who connected without impersonating full privileges.
            fresh = new NamedPipeClientStream(
                ".",
                _serverId,
                PipeDirection.InOut,
                PipeOptions.Asynchronous,
                System.Security.Principal.TokenImpersonationLevel.Identification,
                HandleInheritability.None);
            _pipeClient = fresh;
            _stopping = false;
            generation = ++_connectionGeneration;
        }

        // Clean up any prior stream outside the lock to avoid deadlocks.
        if (oldPipe is not null)
        {
            try { oldPipe.Close(); } catch { }
            try { oldPipe.Dispose(); } catch { }
        }

        return fresh;
    }

    /// <summary>
    /// Synchronously connects to the pipe server using a default timeout of 5 minutes (5 * 60 * 1000 ms).
    /// </summary>
    public void Start() => Start(5 * 60 * 1000);

    /// <summary>
    /// Synchronously connects to the pipe server within <paramref name="timeoutMs"/> milliseconds
    /// and begins listening for incoming messages.
    /// </summary>
    /// <param name="timeoutMs">Maximum time to wait for the server pipe, in milliseconds.</param>
    public void Start(int timeoutMs)
    {
        // Guard clauses: fail if disposed, and do nothing if already connected.
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsConnected) return;

        // Allocate a fresh pipe stream and obtain its generation number.
        var pipe = CreateFreshPipe(out long generation);
        try
        {
            // Block until connected or timeoutMs expires, switch to Message mode, then start async reading.
            pipe.Connect(timeoutMs);
            pipe.ReadMode = PipeTransmissionMode.Message;
            BeginRead(new ReadState(pipe, generation));
        }
        catch
        {
            // On timeout or error, clean up this failed pipe before rethrowing to the caller.
            CleanupFailedConnect(pipe, generation);
            throw;
        }
    }

    /// <summary>
    /// Asynchronously connects to the pipe server without blocking the calling thread (ideal for the WPF UI thread).
    /// </summary>
    /// <param name="timeout">Maximum duration to wait for the server to accept the connection.</param>
    /// <param name="cancellationToken">
    /// Optional <see cref="CancellationToken"/> allowing the caller to cancel the connection attempt early.
    /// </param>
    /// <returns>A <see cref="Task"/> that completes once the pipe is connected and reading has started.</returns>
    public async Task ConnectAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        // Guard clauses: fail if disposed, and return immediately if already connected.
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsConnected) return;

        // Create a fresh pipe stream and record its generation number.
        var pipe = CreateFreshPipe(out long generation);
        try
        {
            // Connect asynchronously (clamping timeout to at least 1 ms), enable Message framing, and begin reading.
            await pipe.ConnectAsync((int)Math.Max(1, timeout.TotalMilliseconds), cancellationToken).ConfigureAwait(false);
            pipe.ReadMode = PipeTransmissionMode.Message;
            BeginRead(new ReadState(pipe, generation));
        }
        catch
        {
            // Dispose the unused pipe on failure or cancellation, then rethrow the exception.
            CleanupFailedConnect(pipe, generation);
            throw;
        }
    }

    /// <summary>
    /// Clears <see cref="_pipeClient"/> if it still points to <paramref name="failedPipe"/> and disposes it.
    /// </summary>
    /// <param name="failedPipe">The pipe stream whose connect attempt failed.</param>
    /// <param name="generation">The generation number assigned when <paramref name="failedPipe"/> was created.</param>
    private void CleanupFailedConnect(NamedPipeClientStream failedPipe, long generation)
    {
        lock (_stateLock)
        {
            // Only clear _pipeClient if another thread has not already replaced it with a newer connection.
            if (ReferenceEquals(_pipeClient, failedPipe) && _connectionGeneration == generation)
            {
                _pipeClient = null;
                _stopping = true;
            }
        }
        try { failedPipe.Dispose(); } catch { }
    }

    /// <summary>
    /// Schedules the next asynchronous read chunk on the pipe stream for <paramref name="state"/>.
    /// </summary>
    /// <param name="state">Per-message read buffer and accumulator bound to one connection generation.</param>
    private void BeginRead(ReadState state)
    {
        // Stop reading if we are shutting down, disposed, or a newer connection generation has superseded this one.
        if (_stopping || _disposed || Volatile.Read(ref _connectionGeneration) != state.Generation)
        {
            state.Accumulator.Dispose();
            return;
        }

        try
        {
            // Start an asynchronous OS read; Windows will invoke EndReadCallBack when data arrives.
            state.Pipe.BeginRead(state.Buffer, 0, state.Buffer.Length, EndReadCallBack, state);
        }
        catch (ObjectDisposedException)
        {
            // Pipe was disposed concurrently; free accumulator and notify disconnect for this generation.
            state.Accumulator.Dispose();
            NotifyDisconnected(state.Generation);
        }
        catch
        {
            // Any other read-start error means the pipe broke; clean up and notify listeners.
            state.Accumulator.Dispose();
            NotifyDisconnected(state.Generation);
        }
    }

    /// <summary>
    /// Callback invoked by Windows when an async <see cref="BeginRead"/> completes.
    /// Accumulates chunks until <c>IsMessageComplete</c> is true, then raises <see cref="MessageReceivedEvent"/>.
    /// </summary>
    /// <param name="result">Async result containing the <see cref="ReadState"/> in <c>AsyncState</c>.</param>
    private void EndReadCallBack(IAsyncResult result)
    {
        // Recover the ReadState and ignore callbacks from disposed or superseded connections.
        var state = (ReadState)result.AsyncState!;
        if (_disposed || Volatile.Read(ref _connectionGeneration) != state.Generation)
        {
            state.Accumulator.Dispose();
            return;
        }

        int readBytes;
        try
        {
            // Finalize the async read and get the count of bytes written into state.Buffer.
            readBytes = state.Pipe.EndRead(result);
        }
        catch
        {
            // Pipe read failed (server closed or stream errored); clean up and fire DisconnectedEvent.
            state.Accumulator.Dispose();
            NotifyDisconnected(state.Generation);
            return;
        }

        if (readBytes > 0)
        {
            // Append the received chunk to our in-memory message accumulator.
            state.Accumulator.Write(state.Buffer, 0, readBytes);

            bool complete;
            try
            {
                // In Message mode, IsMessageComplete tells us if the entire message has arrived.
                complete = state.Pipe.IsMessageComplete;
            }
            catch
            {
                state.Accumulator.Dispose();
                NotifyDisconnected(state.Generation);
                return;
            }

            if (!complete)
            {
                // More chunks remain for this message; issue another read using the same ReadState.
                BeginRead(state);
            }
            else
            {
                // Full message arrived: decode UTF-8 bytes, trim any trailing null characters, and free MemoryStream.
                string message = Encoding.UTF8.GetString(state.Accumulator.GetBuffer(), 0, (int)state.Accumulator.Length)
                    .TrimEnd('\0');
                state.Accumulator.Dispose();

                // Deliver the message to subscribers, then start reading the next message with a fresh ReadState.
                OnMessageReceived(message);
                BeginRead(new ReadState(state.Pipe, state.Generation));
            }
        }
        else
        {
            // Zero bytes read means end-of-stream (the server closed the pipe).
            state.Accumulator.Dispose();
            NotifyDisconnected(state.Generation);
        }
    }

    /// <summary>
    /// Closes the pipe stream and raises <see cref="DisconnectedEvent"/> once for the given <paramref name="generation"/>.
    /// </summary>
    /// <param name="generation">The connection generation that encountered the disconnect.</param>
    private void NotifyDisconnected(long generation)
    {
        NamedPipeClientStream? toClose = null;
        bool shouldNotify = false;

        lock (_stateLock)
        {
            // Only notify if we are not already stopping and this callback belongs to the current generation.
            if (!_stopping && _connectionGeneration == generation)
            {
                _stopping = true;
                toClose = _pipeClient;
                _pipeClient = null;
                shouldNotify = true;
            }
        }

        // Close and dispose the stream outside the lock.
        if (toClose is not null)
        {
            try { toClose.Close(); } catch { }
            try { toClose.Dispose(); } catch { }
        }

        // Fire DisconnectedEvent outside the lock so subscriber code cannot cause deadlocks.
        if (shouldNotify)
            DisconnectedEvent?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Gracefully stops the client connection, drains pending writes if connected, and closes the pipe stream.
    /// </summary>
    public void Stop()
    {
        NamedPipeClientStream? pipe;
        lock (_stateLock)
        {
            // Mark stopping and bump _connectionGeneration so any in-flight read callbacks ignore this old pipe.
            _stopping = true;
            _connectionGeneration++;
            pipe = _pipeClient;
            _pipeClient = null;
        }

        // Nothing to close if there was no active pipe.
        if (pipe is null) return;
        try
        {
            // Give the OS a chance to flush any remaining written bytes before closing the handle.
            if (pipe.IsConnected)
                pipe.WaitForPipeDrain();
        }
        catch { }
        finally
        {
            // Always close and dispose the pipe stream.
            try { pipe.Close(); } catch { }
            try { pipe.Dispose(); } catch { }
        }
    }

    /// <summary>
    /// Asynchronously encodes <paramref name="message"/> as UTF-8 bytes and writes it to the server pipe.
    /// Throws <see cref="IOException"/> if the pipe is disconnected or writing fails.
    /// </summary>
    /// <param name="message">The text payload (typically a serialized JSON envelope) to send.</param>
    /// <returns>A <see cref="Task{TResult}"/> resolving to a <see cref="TaskResult"/> with <c>IsSuccess = true</c>.</returns>
    public async Task<TaskResult> SendMessage(string message)
    {
        // Fast check before awaiting the write semaphore.
        if (!IsConnected)
            throw new IOException("Pipe is not connected.");

        // Wait until no other thread is currently writing to the pipe.
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            // Capture the current pipe stream and its generation inside the state lock.
            NamedPipeClientStream? pipe;
            long generation;
            lock (_stateLock)
            {
                pipe = _pipeClient;
                generation = _connectionGeneration;
            }

            // Re-verify the pipe is still open after acquiring the write lock.
            if (_stopping || _disposed || pipe is null || !pipe.IsConnected)
                throw new IOException("Pipe is not connected.");

            // Encode text to UTF-8 bytes and write + flush asynchronously.
            byte[] buffer = Encoding.UTF8.GetBytes(message);
            try
            {
                await pipe.WriteAsync(buffer).ConfigureAwait(false);
                await pipe.FlushAsync().ConfigureAwait(false);
                return new TaskResult { IsSuccess = true };
            }
            catch (Exception)
            {
                // Writing failed: mark this generation disconnected and rethrow so the caller knows the send failed.
                NotifyDisconnected(generation);
                throw;
            }
        }
        finally
        {
            // Release the semaphore unless Dispose() has already torn it down.
            if (!_disposed)
            {
                try { _writeLock.Release(); } catch (ObjectDisposedException) { }
            }
        }
    }

    /// <summary>
    /// Helper that raises <see cref="MessageReceivedEvent"/> with the decoded incoming message.
    /// </summary>
    /// <param name="message">The complete UTF-8 message received from the server.</param>
    private void OnMessageReceived(string message) =>
        MessageReceivedEvent?.Invoke(this, new MessageReceivedEventArgs { Message = message });

    /// <summary>
    /// Stops the pipe connection and disposes the write semaphore. Part of <see cref="IDisposable"/>.
    /// </summary>
    public void Dispose()
    {
        // Guard clause so calling Dispose() multiple times is harmless.
        if (_disposed) return;
        _disposed = true;
        Stop();
        _writeLock.Dispose();
        GC.SuppressFinalize(this);
    }
}
