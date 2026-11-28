using System.IO.Pipes;
using System.Text;

namespace DataGathering.Pipes;

public class PipeClient : IPipeClient, IDisposable
{
    private const int BufferSize = 65536;
    private readonly string _serverId;
    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private NamedPipeClientStream? _pipeClient;
    private long _connectionGeneration;
    private volatile bool _stopping;
    private bool _disposed;

    public event EventHandler<MessageReceivedEventArgs>? MessageReceivedEvent;
    public event EventHandler? DisconnectedEvent;

    public bool IsConnected
    {
        get
        {
            if (_stopping || _disposed) return false;
            var pipe = Volatile.Read(ref _pipeClient);
            return pipe is not null && pipe.IsConnected;
        }
    }

    public PipeClient(string serverId)
    {
        _serverId = serverId ?? throw new ArgumentNullException(nameof(serverId));
    }

    private sealed class ReadState
    {
        public readonly NamedPipeClientStream Pipe;
        public readonly long Generation;
        public readonly byte[] Buffer = new byte[BufferSize];
        public readonly MemoryStream Accumulator = new();

        public ReadState(NamedPipeClientStream pipe, long generation)
        {
            Pipe = pipe;
            Generation = generation;
        }
    }

    private NamedPipeClientStream CreateFreshPipe(out long generation)
    {
        NamedPipeClientStream? oldPipe;
        NamedPipeClientStream fresh;

        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            oldPipe = _pipeClient;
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

        if (oldPipe is not null)
        {
            try { oldPipe.Close(); } catch { }
            try { oldPipe.Dispose(); } catch { }
        }

        return fresh;
    }

    public void Start() => Start(5 * 60 * 1000);

    public void Start(int timeoutMs)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsConnected) return;

        var pipe = CreateFreshPipe(out long generation);
        try
        {
            pipe.Connect(timeoutMs);
            pipe.ReadMode = PipeTransmissionMode.Message;
            BeginRead(new ReadState(pipe, generation));
        }
        catch
        {
            CleanupFailedConnect(pipe, generation);
            throw;
        }
    }

    public async Task ConnectAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsConnected) return;

        var pipe = CreateFreshPipe(out long generation);
        try
        {
            await pipe.ConnectAsync((int)Math.Max(1, timeout.TotalMilliseconds), cancellationToken).ConfigureAwait(false);
            pipe.ReadMode = PipeTransmissionMode.Message;
            BeginRead(new ReadState(pipe, generation));
        }
        catch
        {
            CleanupFailedConnect(pipe, generation);
            throw;
        }
    }

    private void CleanupFailedConnect(NamedPipeClientStream failedPipe, long generation)
    {
        lock (_stateLock)
        {
            if (ReferenceEquals(_pipeClient, failedPipe) && _connectionGeneration == generation)
            {
                _pipeClient = null;
                _stopping = true;
            }
        }
        try { failedPipe.Dispose(); } catch { }
    }

    private void BeginRead(ReadState state)
    {
        if (_stopping || _disposed || Volatile.Read(ref _connectionGeneration) != state.Generation)
        {
            state.Accumulator.Dispose();
            return;
        }

        try
        {
            state.Pipe.BeginRead(state.Buffer, 0, state.Buffer.Length, EndReadCallBack, state);
        }
        catch (ObjectDisposedException)
        {
            state.Accumulator.Dispose();
            NotifyDisconnected(state.Generation);
        }
        catch
        {
            state.Accumulator.Dispose();
            NotifyDisconnected(state.Generation);
        }
    }

    private void EndReadCallBack(IAsyncResult result)
    {
        var state = (ReadState)result.AsyncState!;
        if (_disposed || Volatile.Read(ref _connectionGeneration) != state.Generation)
        {
            state.Accumulator.Dispose();
            return;
        }

        int readBytes;
        try
        {
            readBytes = state.Pipe.EndRead(result);
        }
        catch
        {
            state.Accumulator.Dispose();
            NotifyDisconnected(state.Generation);
            return;
        }

        if (readBytes > 0)
        {
            state.Accumulator.Write(state.Buffer, 0, readBytes);

            bool complete;
            try
            {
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
                BeginRead(state);
            }
            else
            {
                string message = Encoding.UTF8.GetString(state.Accumulator.GetBuffer(), 0, (int)state.Accumulator.Length)
                    .TrimEnd('\0');
                state.Accumulator.Dispose();

                OnMessageReceived(message);
                BeginRead(new ReadState(state.Pipe, state.Generation));
            }
        }
        else
        {
            state.Accumulator.Dispose();
            NotifyDisconnected(state.Generation);
        }
    }

    private void NotifyDisconnected(long generation)
    {
        NamedPipeClientStream? toClose = null;
        bool shouldNotify = false;

        lock (_stateLock)
        {
            if (!_stopping && _connectionGeneration == generation)
            {
                _stopping = true;
                toClose = _pipeClient;
                _pipeClient = null;
                shouldNotify = true;
            }
        }

        if (toClose is not null)
        {
            try { toClose.Close(); } catch { }
            try { toClose.Dispose(); } catch { }
        }

        if (shouldNotify)
            DisconnectedEvent?.Invoke(this, EventArgs.Empty);
    }

    public void Stop()
    {
        NamedPipeClientStream? pipe;
        lock (_stateLock)
        {
            _stopping = true;
            _connectionGeneration++;
            pipe = _pipeClient;
            _pipeClient = null;
        }

        if (pipe is null) return;
        try
        {
            if (pipe.IsConnected)
                pipe.WaitForPipeDrain();
        }
        catch { }
        finally
        {
            try { pipe.Close(); } catch { }
            try { pipe.Dispose(); } catch { }
        }
    }

    public async Task<TaskResult> SendMessage(string message)
    {
        if (!IsConnected)
            throw new IOException("Pipe is not connected.");

        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            NamedPipeClientStream? pipe;
            long generation;
            lock (_stateLock)
            {
                pipe = _pipeClient;
                generation = _connectionGeneration;
            }

            if (_stopping || _disposed || pipe is null || !pipe.IsConnected)
                throw new IOException("Pipe is not connected.");

            byte[] buffer = Encoding.UTF8.GetBytes(message);
            try
            {
                await pipe.WriteAsync(buffer).ConfigureAwait(false);
                await pipe.FlushAsync().ConfigureAwait(false);
                return new TaskResult { IsSuccess = true };
            }
            catch (Exception)
            {
                NotifyDisconnected(generation);
                throw;
            }
        }
        finally
        {
            if (!_disposed)
            {
                try { _writeLock.Release(); } catch (ObjectDisposedException) { }
            }
        }
    }

    private void OnMessageReceived(string message) =>
        MessageReceivedEvent?.Invoke(this, new MessageReceivedEventArgs { Message = message });

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _writeLock.Dispose();
        GC.SuppressFinalize(this);
    }
}
