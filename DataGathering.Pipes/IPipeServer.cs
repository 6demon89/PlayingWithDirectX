namespace DataGathering.Pipes;

public interface IPipeServer : IPipeChannel, IDisposable
{
    /// <summary>
    /// This event is fired when a message is received 
    /// </summary>
    event EventHandler<MessageReceivedEventArgs> MessageReceivedEvent;

    /// <summary>
    /// This event is fired when a client connects 
    /// </summary>
    event EventHandler<ClientConnectedEventArgs> ClientConnectedEvent;

    /// <summary>
    /// This event is fired when a client disconnects 
    /// </summary>
    event EventHandler<ClientDisconnectedEventArgs> ClientDisconnectedEvent;

    /// <summary>
    /// Gets the server id
    /// </summary>
    /// <value>
    /// The server id
    /// </value>
    string ServerId { get; }

    /// <summary>
    /// This method sends the given message asynchronously over the communication channel
    /// </summary>
    /// <param name="message">Comunication Message</param>
    /// <returns>A task of TaskResult</returns>
    Task<TaskResult> SendMessage(string message);
}
