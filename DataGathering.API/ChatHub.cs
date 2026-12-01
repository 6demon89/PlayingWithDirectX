// ============================================================================
// File: DataGathering.API/ChatHub.cs
// Purpose: Defines the ChatHub SignalR Hub, which acts like a live radio
//          broadcast booth pushing messages instantly to all connected
//          clients over WebSockets.
// Solution Role: Mapped at the "/Chat" endpoint in Program.cs so web and
//                desktop clients can exchange real-time messages.
// C# Keywords: using, namespace, public, class, inheritance (: Hub), async,
//              Task, await, expression-bodied method (=&gt;).
// ============================================================================

using Microsoft.AspNetCore.SignalR;

namespace DataGathering.API;

/// <summary>
/// SignalR Hub enabling real-time, two-way WebSocket-style messaging between the API
/// server and connected web/desktop clients at the &quot;/Chat&quot; endpoint.
/// </summary>
/// <remarks>
/// Inheriting from SignalR's <see cref="Hub"/> gives this class built-in <c>Clients</c> tracking,
/// similar to a switchboard operator who can broadcast announcements to every connected caller at once.
/// </remarks>
public class ChatHub : Hub
{
    /// <summary>
    /// Broadcasts a message to every currently connected SignalR client.
    /// </summary>
    /// <remarks>
    /// The <c>=&gt;</c> syntax is an expression-bodied method shorthand for a single-statement method.
    /// </remarks>
    /// <param name="user">Display name of the sender.</param>
    /// <param name="message">The text message to broadcast.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous broadcast operation.</returns>
    public async Task SendMessage(string user, string message)
        => await Clients.All.SendAsync("ReceiveMessage", user, message);
}
