using System.IO.Pipes;
using System.Text;

namespace DataGathering.Pipes;

public class PipeClient : IPipeClient
{
    private readonly NamedPipeClientStream _pipeClient;

    public event EventHandler<MessageReceivedEventArgs> MessageReceivedEvent;
    private const int BufferSize = 2048;

    public PipeClient(string serverId) => _pipeClient =
        new NamedPipeClientStream(".", serverId,
            PipeDirection.InOut,
            PipeOptions.Asynchronous,
            System.Security.Principal.TokenImpersonationLevel.Identification,
            System.IO.HandleInheritability.Inheritable);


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

    public void Start()
    {
        // 5 minutes
        //_pipeClient.TransmissionMode = PipeTransmissionMode.Message;
        const int tryConnectTimeout = 5 * 60 * 1000;
        if (!_pipeClient.IsConnected)
            _pipeClient.Connect(tryConnectTimeout);
        _pipeClient.ReadMode = PipeTransmissionMode.Message;
        BeginRead(new Info());
    }
    private void BeginRead(Info info)
    {
        try
        {
            _pipeClient.BeginRead(info.Buffer, 0, BufferSize, EndReadCallBack, info);
        }
        catch (Exception ex)
        {
            //Logger.Error(ex);
            //throw;
        }
    }

    private void EndReadCallBack(IAsyncResult result)
    {
        var readBytes = _pipeClient.EndRead(result);
        if (readBytes > 0)
        {
            var info = (Info)result.AsyncState;

            // Get the read bytes and append them
            info.StringBuilder.Append(Encoding.UTF8.GetString(info.Buffer, 0, readBytes));

            if (!_pipeClient.IsMessageComplete) // Message is not complete, continue reading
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
    }

    public void Stop()
    {
        try
        {
            _pipeClient.WaitForPipeDrain();
        }
        finally
        {
            _pipeClient.Close();
            _pipeClient.Dispose();
        }
    }

    public Task<TaskResult> SendMessage(string message)
    {
        var taskCompletionSource = new TaskCompletionSource<TaskResult>();

        if (_pipeClient.IsConnected)
        {
            var buffer = Encoding.UTF8.GetBytes(message);
            _pipeClient.BeginWrite(buffer, 0, buffer.Length, asyncResult =>
            {
                try
                {
                    taskCompletionSource.SetResult(EndWriteCallBack(asyncResult));
                }
                catch (Exception ex)
                {
                    taskCompletionSource.SetException(ex);
                }
            }, null);
        }
        else
        {
            throw new IOException("pipe is not connected");
        }

        return taskCompletionSource.Task;
    }

    /// <summary>
    /// This callback is called when the BeginWrite operation is completed.
    /// It can be called whether the connection is valid or not.
    /// </summary>
    /// <param name="asyncResult">Async Operation result</param>
    /// <returns>Task result</returns>
    private TaskResult EndWriteCallBack(IAsyncResult asyncResult)
    {
        _pipeClient.EndWrite(asyncResult);
        _pipeClient.Flush();

        return new TaskResult { IsSuccess = true };
    }

    private void OnMessageReceived(string message) => MessageReceivedEvent?.Invoke(this, new MessageReceivedEventArgs { Message = message });
}
