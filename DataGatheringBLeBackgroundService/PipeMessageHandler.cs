// ============================================================================
// File: DataGatheringBLeBackgroundService/PipeMessageHandler.cs
// Purpose: Defines the PipeMessageHandler class, which acts like a customer
//          support router reading incoming Named Pipe text commands (such as
//          "ble") and replying with stored data from Worker.
// Solution Role: Instantiated by PipeComService to implement IMessageHandler
//                and bridge Named Pipe clients with Worker via
//                WeakReferenceMessenger.
// C# Keywords: using, namespace, public, class, interface (: IMessageHandler),
//              private, readonly, async, Task, await, switch, StringBuilder, ??, ?..
// ============================================================================

using CommunityToolkit.Mvvm.Messaging;
using DataGathering.Pipes;
using System.Text;

namespace DataGatheringBLeBackgroundService;

/// <summary>
/// Implements <see cref="IMessageHandler"/> to parse incoming Named Pipe text commands
/// and reply with requested BLE data or status responses.
/// </summary>
/// <remarks>
/// Think of <see cref="PipeMessageHandler"/> as a command dispatcher: when a client sends
/// text such as <c>&quot;ble&quot;</c>, this handler sends an in-memory request to <see cref="Worker"/>
/// and writes the formatted results back over the Named Pipe.
/// </remarks>
public class PipeMessageHandler : IMessageHandler
{
    /// <summary>Logger for recording warnings, debug traces, and errors while handling pipe messages.</summary>
    private readonly ILogger<PipeMessageHandler> _logger;

    /// <summary>
    /// Initializes a new instance of <see cref="PipeMessageHandler"/>.
    /// </summary>
    /// <param name="logger">Logger instance for this handler.</param>
    public PipeMessageHandler(
    ILogger<PipeMessageHandler> logger
        )
    {
        // Save the injected logger.
        _logger = logger;
    }

    /// <summary>
    /// Validates and processes an incoming Named Pipe message asynchronously.
    /// </summary>
    /// <param name="e">Event arguments containing the message text and client ID.</param>
    /// <param name="pipeServer">The server used to send replies back to the client.</param>
    /// <param name="clientId">The ID of the requesting client.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous command execution.</returns>
    public async Task HandleMessageAsync(MessageReceivedEventArgs e, PipeServer pipeServer, string clientId)
    {
        // Guard clause: ignore invalid or empty requests where message or client ID is missing.
        if (e is null || string.IsNullOrEmpty(e.Message) || clientId is null || string.IsNullOrEmpty(e.ClientID))
        {
            _logger.LogWarning("Received empty message or client ID.");
            return;
        }
        // "??" is the null-coalescing operator: if clientId is null, fall back to "Client ID missing".
        _logger.LogDebug($"{clientId ?? "Client ID missing"} {e.Message}");

        // Normalize the command to lowercase and dispatch based on the recognized command string.
        switch (e.Message.ToLower())
        {
            case "ble":
                // Ask the Worker (via CommunityToolkit's WeakReferenceMessenger) for recent BLE advertisements.
                var result = await WeakReferenceMessenger.Default.Send(new RequestBLEDataMessage());
                // If data was returned, build a single combined string using StringBuilder (efficient text concatenation).
                if (result != null)
                {
                    StringBuilder sb = new StringBuilder();
                    foreach (var item in result)
                        sb.Append(item.ToString());
                    await pipeServer.SendMessage(sb.ToString(), clientId);
                }
                else
                    // Notify the client if no data could be retrieved.
                    await pipeServer.SendMessage("Could not get the data from the storage", clientId);
                break;
        }
        //string commandString = e.Message.Split(':')[0];
        //if (!Enum.TryParse(commandString, out PIPE_COMMAND_TYPE command))
        //{
        //    await pipeServer.SendMessage($"Unknown command received: {e.Message}.", e.ClientID);
        //    return;
        //}

        //try
        //{
        //    switch (command)
        //    {
        //        case PIPE_COMMAND_TYPE.GET_VERSION:
        //            await HandleGetVersion(pipeServer,clientId!);
        //            break;
        //        case PIPE_COMMAND_TYPE.GET_AVAILABLE_CONNECTION:
        //            await HandleGetAvailableConnection(pipeServer,clientId!);
        //            break;
        //        default:                    
        //            await HandleUnknownCommand(e.Message, pipeServer, clientId!);
        //            break;
        //    }
        //}
        //catch (Exception ex)
        //{
        //    _logger.LogError(ex, "Error processing message: {Message}", e.Message);
        //    await pipeServer.SendMessage($"Error processing message: {ex.Message}", e.ClientID);
        //    return;
        //}
    }

    /// <summary>
    /// Placeholder helper intended to send available serial/dongle connections to a client.
    /// </summary>
    /// <param name="pipeServer">The pipe server used to reply.</param>
    /// <param name="clientId">Target client identifier.</param>
    /// <returns>A completed <see cref="Task"/>.</returns>
    private async Task HandleGetAvailableConnection(PipeServer pipeServer, string clientId)
    {

    }

    /// <summary>
    /// Replies to the client with the running application's assembly version string.
    /// </summary>
    /// <remarks>
    /// Uses <c>?.</c> (null-conditional operator) to safely access properties without crashing if any step is <c>null</c>.
    /// </remarks>
    /// <param name="pipeServer">The pipe server used to reply.</param>
    /// <param name="clientId">Target client identifier.</param>
    /// <returns>A <see cref="Task"/> representing the send operation.</returns>
    private async Task HandleGetVersion(PipeServer pipeServer, string clientId)
        => await pipeServer.SendMessage("Version:" +
            System.Reflection.Assembly.GetEntryAssembly()?.GetName()?.Version?.ToString(),
            clientId);

    /// <summary>
    /// Replies to the client stating that the received command was not recognized.
    /// </summary>
    /// <param name="message">The unrecognized command text.</param>
    /// <param name="pipeServer">The pipe server used to reply.</param>
    /// <param name="clientId">Target client identifier.</param>
    /// <returns>A <see cref="Task"/> representing the send operation.</returns>
    private async Task HandleUnknownCommand(string message, PipeServer pipeServer, string clientId)
        => await pipeServer.SendMessage($"Unknown command received: {message}.", clientId);
}
