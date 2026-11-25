using Microsoft.Extensions.Logging;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace DataGathering.Pipes;

internal class InternalPipeServer : IPipeServer, IDisposable
{
    private readonly ILogger<InternalPipeServer> _logger;
    public readonly string Id;
    private const int BufferSize = 65536;
    private readonly NamedPipeServerStream _pipeServer;
    private readonly object _lockingObject = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private volatile bool _isStopping;
    private bool _disposed;

    public InternalPipeServer(string pipeName, int maxNumberOfServerInstances, ILogger<InternalPipeServer> logger)
    {
        _logger = logger;
        var pipeSecurity = new PipeSecurity();
        pipeSecurity.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance,
            AccessControlType.Allow));

        pipeSecurity.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        pipeSecurity.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.InteractiveSid, null),
            PipeAccessRights.ReadWrite,
            AccessControlType.Allow));

        _pipeServer = NamedPipeServerStreamConstructors.New(
            pipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances,
            PipeTransmissionMode.Message,
            PipeOptions.Asynchronous,
            BufferSize,
            BufferSize,
            pipeSecurity);

        Id = Guid.NewGuid().ToString();
    }

    private sealed class ReadState
    {
        public readonly byte[] Buffer = new byte[BufferSize];
        public readonly MemoryStream Accumulator = new();
    }

    public bool IsConnected => !_isStopping && !_disposed && _pipeServer.IsConnected;

    public async Task<TaskResult> SendMessage(string message)
    {
        if (!IsConnected)
            return new TaskResult { IsSuccess = false, ErrorMessage = "Pipe is not connected." };

        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!IsConnected)
                return new TaskResult { IsSuccess = false, ErrorMessage = "Pipe is not connected." };

            byte[] buffer = Encoding.UTF8.GetBytes(message);
            await _pipeServer.WriteAsync(buffer).ConfigureAwait(false);
            await _pipeServer.FlushAsync().ConfigureAwait(false);
            return new TaskResult { IsSuccess = true };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error writing to pipe client {ClientId}; closing broken connection.", Id);
            HandleDisconnect();
            return new TaskResult { IsSuccess = false, ErrorMessage = ex.Message };
        }
        finally
        {
            if (!_disposed)
            {
                try { _writeLock.Release(); } catch (ObjectDisposedException) { }
            }
        }
    }

    public event EventHandler<ClientConnectedEventArgs>? ClientConnectedEvent;
    public event EventHandler<ClientDisconnectedEventArgs>? ClientDisconnectedEvent;
    public event EventHandler<MessageReceivedEventArgs>? MessageReceivedEvent;
    public event EventHandler<string>? WaitFailedEvent;

    public string ServerId => Id;

    public void Start()
    {
        try
        {
            _pipeServer.BeginWaitForConnection(WaitForConnectionCallBack, null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start waiting for pipe connection.");
            throw;
        }
    }

    public void Stop()
    {
        lock (_lockingObject)
        {
            if (_isStopping) return;
            _isStopping = true;
        }

        try
        {
            if (_pipeServer.IsConnected)
                _pipeServer.Disconnect();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Ignoring disconnect error while stopping pipe {ClientId}.", Id);
        }
        finally
        {
            try { _pipeServer.Close(); } catch { }
            try { _pipeServer.Dispose(); } catch { }
        }
    }

    private void BeginRead(ReadState state)
    {
        if (_isStopping || _disposed) return;

        try
        {
            _pipeServer.BeginRead(state.Buffer, 0, state.Buffer.Length, EndReadCallBack, state);
        }
        catch (ObjectDisposedException) { }
        catch (IOException)
        {
            HandleDisconnect();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error beginning read on pipe {ClientId}.", Id);
            HandleDisconnect();
        }
    }

    private void WaitForConnectionCallBack(IAsyncResult result)
    {
        if (_isStopping) return;

        lock (_lockingObject)
        {
            if (_isStopping) return;
            try
            {
                _pipeServer.EndWaitForConnection(result);
            }
            catch (ObjectDisposedException) { return; }
            catch (IOException ex)
            {
                _logger.LogDebug(ex, "Transient handshake IO error on pipe listener {ClientId}; recycling listener.", Id);
                _isStopping = true;
                WaitFailedEvent?.Invoke(this, Id);
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error completing pipe connection for {ClientId}; recycling listener.", Id);
                _isStopping = true;
                WaitFailedEvent?.Invoke(this, Id);
                return;
            }
        }

        OnConnected();
        BeginRead(new ReadState());
    }

    private void EndReadCallBack(IAsyncResult result)
    {
        if (_isStopping) return;

        int readBytes;
        try
        {
            readBytes = _pipeServer.EndRead(result);
        }
        catch (ObjectDisposedException) { return; }
        catch (IOException)
        {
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
            var state = (ReadState)result.AsyncState!;
            state.Accumulator.Write(state.Buffer, 0, readBytes);

            bool complete;
            try
            {
                complete = _pipeServer.IsMessageComplete;
            }
            catch
            {
                HandleDisconnect();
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
            if (result.AsyncState is ReadState state)
                state.Accumulator.Dispose();
            HandleDisconnect();
        }
    }

    private void HandleDisconnect()
    {
        bool shouldNotify = false;
        lock (_lockingObject)
        {
            if (!_isStopping)
            {
                _isStopping = true;
                shouldNotify = true;
            }
        }

        if (shouldNotify)
        {
            OnDisconnected();
            try { _pipeServer.Close(); } catch { }
            try { _pipeServer.Dispose(); } catch { }
        }
    }

    private void OnMessageReceived(string message) =>
        MessageReceivedEvent?.Invoke(this, new MessageReceivedEventArgs { ClientID = Id, Message = message });

    private void OnConnected() =>
        ClientConnectedEvent?.Invoke(this, new ClientConnectedEventArgs { ClientId = Id });

    private void OnDisconnected() =>
        ClientDisconnectedEvent?.Invoke(this, new ClientDisconnectedEventArgs { ClientId = Id });

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _writeLock.Dispose();
        GC.SuppressFinalize(this);
    }
}
