// ============================================================================
// File: DataGathering.API/LocalPipeClient.cs
// Purpose: Defines the LocalPipeClient class, which works like a walkie-talkie
//          console client that connects to the background service over a
//          Windows Named Pipe, sends typed commands, and prints replies.
// Solution Role: Helper in DataGathering.API that communicates with
//                DataGatheringBLeBackgroundService using DataGathering.Pipes.
// C# Keywords: using, namespace, public, class, var, event (+=), bool, while,
//              if/else, private, static, void, object?.
// ============================================================================

using DataGathering.Pipes;

namespace DataGathering.API;

/// <summary>
/// Interactive console-based client that connects to the background service over a
/// Windows Named Pipe (a fast local inter-process communication channel between two apps
/// on the same machine).
/// </summary>
/// <remarks>
/// Think of a Named Pipe as a private intercom wire between two programs running on the same PC:
/// <see cref="LocalPipeClient"/> connects to the pipe, listens for replies on a background event,
/// and forwards each line you type until you enter <c>&quot;quit&quot;</c>.
/// </remarks>
public class LocalPipeClient
{
    /// <summary>
    /// Opens a connection to the named pipe server, prints incoming replies, and reads
    /// text commands typed into the console until the user enters &quot;quit&quot;.
    /// </summary>
    public LocalPipeClient()
    {
        // Create a pipe client targeting the shared pipe name defined in DataGathering.Pipes.
        var client = new PipeClient(PipeServerNames.PipeName);
        // Subscribe ("+=") our handler method so it runs whenever the server sends a message back.
        client.MessageReceivedEvent += PipeClient_MessageReceivedEvent;
        // Connect to the background service's pipe server and start listening.
        client.Start();
        Console.WriteLine("Initializing Pipe Complete");
        // Loop continuously until the user types "quit".
        bool isQuitRequested = false;
        while (!isQuitRequested)
        {
            // Wait for a line of text typed by the user in the console.
            var command = Console.ReadLine();
            // Skip blank lines or null input and prompt again on the next iteration.
            if (string.IsNullOrEmpty(command))
                continue;
            // Exit the loop if the user requested to quit; otherwise send the text over the pipe.
            if (command == "quit")
                isQuitRequested = true;
            else
                client.SendMessage(command);
        }
    }

    /// <summary>
    /// Event callback executed whenever a message arrives from the Named Pipe server.
    /// </summary>
    /// <remarks>
    /// <c>object? sender</c> uses a nullable reference type (<c>?</c>), meaning <c>sender</c> may be <c>null</c>.
    /// </remarks>
    /// <param name="sender">The object that raised the event (may be null).</param>
    /// <param name="e">Event data containing the received message text.</param>
    private static void PipeClient_MessageReceivedEvent(object? sender, MessageReceivedEventArgs e)
    {
        // Print the server's response directly to the console.
        Console.WriteLine(e.Message);
    }
}
