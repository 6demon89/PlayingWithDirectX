using System.IO.Pipes;
using System.Text;

namespace DataGathering.Pipes;

public class PipeClient : IPipeClient, IDisposable
{
    private const int BufferSize = 65536;
    private readonly NamedPipeClientStream _pipeClient;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private volatile bool _stopping;
    private bool _disposed;

    public event EventHandler<MessageReceivedEventArgs>? MessageReceivedEvent;
    public event EventHandler? DisconnectedEvent;

    public bool IsConnected => !_stopping && !_disposed && _pipeClient.IsConnected;

    public PipeClient(string serverId) => _pipeClient =
        new NamedPipeClientStream(
            ".",
            serverId,
            PipeDirection.InOut,
            PipeOptions.Asynchronous,
            System.Security.Principal.TokenImpersonationLevel.Identification,
            HandleInheritability.None);

    private sealed class ReadState
    {
        public readonly byte[] Buffer = new byte[BufferSize];
        public readonly MemoryStream Accumulator = new();
    }

    public void Start() => Start(5 * 60 * 1000);

    public void Start(int timeoutMs)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_pipeClient.IsConnected)
            _pipeClient.Connect(timeoutMs);
        _pipeClient.ReadMode = PipeTransmissionMode.Message;
        BeginRead(new ReadState());
    }

    public async Task ConnectAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_pipeClient.IsConnected)
            await _pipeClient.ConnectAsync((int)timeout.TotalMilliseconds, cancellationToken).ConfigureAwait(false);
        _pipeClient.ReadMode = PipeTransmissionMode.Message;
        BeginRead(new ReadState());
    }

    private void BeginRead(ReadState state)
    {
        if (_stopping || _disposed) return;

        try
        {
            _pipeClient.BeginRead(state.Buffer, 0, state.Buffer.Length, EndReadCallBack, state);
        }
        catch (ObjectDisposedException) { }
        catch (IOException)
        {
            NotifyDisconnected();
        }
        catch
        {
            NotifyDisconnected();
        }
    }

    private void EndReadCallBack(IAsyncResult result)
    {
        if (_stopping || _disposed) return;

        int readBytes;
        try
        {
            readBytes = _pipeClient.EndRead(result);
        }
        catch
        {
            if (result.AsyncState is ReadState s) s.Accumulator.Dispose();
            NotifyDisconnected();
            return;
        }

        if (readBytes > 0)
        {
            var state = (ReadState)result.AsyncState!;
            state.Accumulator.Write(state.Buffer, 0, readBytes);

            bool complete;
            try
            {
                complete = _pipeClient.IsMessageComplete;
            }
            catch
            {
                state.Accumulator.Dispose();
                NotifyDisconnected();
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
                BeginRead(new ReadState());
            }
        }
        else
        {
            if (result.AsyncState is ReadState s) s.Accumulator.Dispose();
            NotifyDisconnected();
        }
    }

    private void NotifyDisconnected()
    {
        if (_stopping) return;
        _stopping = true;
        DisconnectedEvent?.Invoke(this, EventArgs.Empty);
    }

    public void Stop()
    {
        _stopping = true;
        try
        {
            if (_pipeClient.IsConnected)
                _pipeClient.WaitForPipeDrain();
        }
        catch { }
        finally
        {
            try { _pipeClient.Close(); } catch { }
            try { _pipeClient.Dispose(); } catch { }
        }
    }

    public async Task<TaskResult> SendMessage(string message)
    {
        if (!IsConnected)
            throw new IOException("Pipe is not connected.");

        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!IsConnected)
                throw new IOException("Pipe is not connected.");

            byte[] buffer = Encoding.UTF8.GetBytes(message);
            await _pipeClient.WriteAsync(buffer).ConfigureAwait(false);
            await _pipeClient.FlushAsync().ConfigureAwait(false);
            return new TaskResult { IsSuccess = true };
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
