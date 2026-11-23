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
    private const int BufferSize = 2048;
    private readonly NamedPipeServerStream _pipeServer;
    private readonly object _lockingObject = new object();
    private bool _isStopping;

    public InternalPipeServer(string pipeName, int maxNumberOfServerInstances, ILogger<InternalPipeServer> logger)
    {
        _logger = logger;
        var pipeSecurity = new PipeSecurity();
        // Allow Everyone (most permissive)
        pipeSecurity.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance,
            AccessControlType.Allow));

        // Allow Local System (the service itself)
        pipeSecurity.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        // Allow the interactive user (optional but recommended)
        pipeSecurity.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.InteractiveSid, null),
            PipeAccessRights.ReadWrite,
            AccessControlType.Allow));

        var server = NamedPipeServerStreamConstructors.New(
                pipeName,
                PipeDirection.InOut,
                maxNumberOfServerInstances,
                PipeTransmissionMode.Message,
                PipeOptions.Asynchronous,
                4096, 4096,
                pipeSecurity);

        if (server is not null)
            _pipeServer = server;
        Id = Guid.NewGuid().ToString();
    }

    private class Info
    {
        public readonly byte[] Buffer;
        public readonly StringBuilder StringBuilder;

        public Info()
        {
            Buffer = new byte[BufferSize];
            StringBuilder = new StringBuilder();
        }
    }
    private readonly SemaphoreSlim _writeLock = new SemaphoreSlim(1, 1);
    public Task<TaskResult> SendMessage(string message)
    {
        var taskCompletionSource = new TaskCompletionSource<TaskResult>();
        if (_pipeServer.IsConnected)
        {
            _writeLock.Wait();
            try
            {

                var buffer = Encoding.UTF8.GetBytes(message);
                _pipeServer.BeginWrite(buffer, 0, buffer.Length, asyncResult =>
                {
                    try
                    {
                        taskCompletionSource.SetResult(EndWriteCallBack(asyncResult));
                    }
                    catch (Exception ex)
                    {
                        taskCompletionSource.SetException(ex);
                        taskCompletionSource.SetResult(new TaskResult
                        { IsSuccess = false, ErrorMessage = ex.Message });
                    }
                }, null);
            }
            finally
            {
                _writeLock.Release();
            }
        }
        else
        {
            throw new IOException("pipe is not connected");
        }

        return taskCompletionSource.Task;
    }

    private TaskResult EndWriteCallBack(IAsyncResult asyncResult)
    {
        try
        {
            _pipeServer.EndWrite(asyncResult);
            _pipeServer.Flush();
            return new TaskResult { IsSuccess = true };
        }
        catch (Exception ex)
        {
            _logger.LogError($"Error in EndWriteCallBack: {ex.Message}");
            return new TaskResult { IsSuccess = false, ErrorMessage = ex.Message };
        }
        _pipeServer.EndWrite(asyncResult);
        _pipeServer.Flush();

        return new TaskResult { IsSuccess = true };
    }

    public event EventHandler<ClientConnectedEventArgs>? ClientConnectedEvent;

    public event EventHandler<ClientDisconnectedEventArgs>? ClientDisconnectedEvent;

    public event EventHandler<MessageReceivedEventArgs>? MessageReceivedEvent;


    public string ServerId { get => Id; }

    public void Start()
    {
        try
        {
            _pipeServer.BeginWaitForConnection(WaitForConnectionCallBack, null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex.Message, new { ex.StackTrace });
            throw;
        }
    }

    /// <summary>
    /// This method disconnects, closes and disposes the server
    /// </summary>
    public void Stop()
    {
        _isStopping = true;

        try
        {
            if (_pipeServer.IsConnected)
            {
                _pipeServer.Disconnect();
            }
        }
        catch (Exception ex)
        {
            //Logger.Error(ex);
            throw;
        }
        finally
        {
            _pipeServer.Close();
            _pipeServer.Dispose();
        }
    }

    /// <summary>
    /// This method begins an asynchronous read operation.
    /// </summary>
    private void BeginRead(Info info)
    {
        try
        {
            _pipeServer.BeginRead(info.Buffer, 0, BufferSize, EndReadCallBack, info);
        }
        catch (Exception ex)
        {
            //Logger.Error(ex);
            throw;
        }
    }

    /// <summary>
    /// This callback is called when the async WaitForConnection operation is completed,
    /// whether a connection was made or not. WaitForConnection can be completed when the server disconnects.
    /// </summary>
    private void WaitForConnectionCallBack(IAsyncResult result)
    {
        if (!_isStopping)
        {
            lock (_lockingObject)
            {
                if (!_isStopping)
                {
                    // Call EndWaitForConnection to complete the connection operation
                    _pipeServer.EndWaitForConnection(result);

                    OnConnected();

                    BeginRead(new Info());
                }
            }
        }
    }

    /// <summary>
    /// This callback is called when the BeginRead operation is completed.
    /// We can arrive here whether the connection is valid or not
    /// </summary>
    private void EndReadCallBack(IAsyncResult result)
    {
        var readBytes = _pipeServer.EndRead(result);
        if (readBytes > 0)
        {
            var info = (Info)result.AsyncState;

            // Get the read bytes and append them
            info.StringBuilder.Append(Encoding.UTF8.GetString(info.Buffer, 0, readBytes));

            if (!_pipeServer.IsMessageComplete) // Message is not complete, continue reading
            {
                BeginRead(info);
            }
            else // Message is completed
            {
                // Finalize the received string and fire MessageReceivedEvent
                var message = info.StringBuilder.ToString().TrimEnd('\0');

                OnMessageReceived(message);

                // Begin a new reading operation
                BeginRead(new Info());
            }
        }
        else // When no bytes were read, it can mean that the client have been disconnected
        {
            if (!_isStopping)
            {
                lock (_lockingObject)
                {
                    if (!_isStopping)
                    {
                        OnDisconnected();
                        Stop();
                    }
                }
            }
        }
    }

    /// <summary>
    /// This method fires MessageReceivedEvent with the given message
    /// </summary>
    private void OnMessageReceived(string message)
    {
        MessageReceivedEvent?.Invoke(this, new MessageReceivedEventArgs { ClientID = Id, Message = message });
    }

    /// <summary>
    /// This method fires ConnectedEvent 
    /// </summary>
    private void OnConnected()
    {
        ClientConnectedEvent?.Invoke(this, new ClientConnectedEventArgs { ClientId = Id });
    }

    /// <summary>
    /// This method fires DisconnectedEvent 
    /// </summary>
    private void OnDisconnected()
    {
        ClientDisconnectedEvent?.Invoke(this, new ClientDisconnectedEventArgs { ClientId = Id });
    }

    public void Dispose()
    {
        try
        {
            Stop();
            _pipeServer.Dispose();
        }
        finally
        {
            GC.SuppressFinalize(this);
        }
    }
}
