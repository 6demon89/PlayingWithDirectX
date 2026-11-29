// ============================================================================
// File: EventHandlerExtensions.cs
// Role: Provides a thread-safe helper for raising .NET events across threads.
//
// How Named Pipes IPC works in this solution:
//   Named Pipe servers and clients receive messages on background OS I/O
//   threads while the WPF UI or CoreService may subscribe or unsubscribe from
//   events on different threads. This helper lets the IPC layer safely notify
//   subscribers without crashing if the last subscriber detaches mid-call.
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// Contains extension methods for <see cref="EventHandler{TEventArgs}"/>.
/// The <c>static class</c> modifier means you never create an instance of this
/// class with <c>new</c>; its methods act as utility helpers attached to existing types.
/// </summary>
public static class EventHandlerExtensions
{
    /// <summary>
    /// Safely invokes an <see cref="EventHandler{T}"/> event in a multithreaded environment
    /// without throwing a <see cref="NullReferenceException"/> if no handlers are attached
    /// or if a subscriber unsubscribes concurrently.
    ///
    /// C# syntax notes:
    /// - Extension method: The <c>this</c> keyword before the first parameter lets callers
    ///   write <c>myEvent.SafeInvoke(this, args)</c> as if <c>SafeInvoke</c> were built into <c>EventHandler&lt;T&gt;</c>.
    /// - <c>@event</c>: The <c>@</c> prefix allows using the reserved C# keyword <c>event</c> as a variable name.
    /// - Generic constraint <c>where T : EventArgs</c>: Restricts the generic type <c>T</c> so it must be
    ///   <see cref="EventArgs"/> or a subclass of it.
    /// </summary>
    /// <typeparam name="T">The specific <see cref="EventArgs"/> subtype carried by the event.</typeparam>
    /// <param name="event">The event delegate to invoke (may be <c>null</c> if nothing is subscribed).</param>
    /// <param name="sender">The object that is raising the event (usually <c>this</c>).</param>
    /// <param name="eventArgs">The event data object passed to every subscribed listener.</param>
    public static void SafeInvoke<T>(this EventHandler<T> @event, object sender, T eventArgs)
        where T : EventArgs
    {
        // Use the null-conditional operator (?.) to invoke the delegate only if @event is not null.
        // Because delegates are immutable and passed by value into this method parameter,
        // another thread unsubscribing from the original event field cannot turn this local copy null.
        @event?.Invoke(sender, eventArgs);
    }
}
