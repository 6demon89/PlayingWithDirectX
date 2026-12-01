// ============================================================================
// File: DataGatheringBLeBackgroundService/RequestBLEDataMessage.cs
// Purpose: Defines the RequestBLEDataMessage class, which acts like an
//          in-process order ticket sent over WeakReferenceMessenger asking
//          Worker to fetch stored BLE advertisements asynchronously.
// Solution Role: Sent by PipeMessageHandler when a Named Pipe client sends
//                "ble", and answered by Worker with recent BleAdvertisement rows.
// C# Keywords: using, namespace, public, class, inheritance
//              (: AsyncRequestMessage&lt;T&gt;), List&lt;T&gt;.
// ============================================================================

using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Messaging.Messages;
using DataGathering.DataContext;

namespace DataGatheringBLeBackgroundService;

/// <summary>
/// Asynchronous request message sent via <see cref="WeakReferenceMessenger"/> to fetch
/// a <c>List&lt;BleAdvertisement&gt;</c> (generic list of stored BLE packets) from <see cref="Worker"/>.
/// </summary>
/// <remarks>
/// Inheriting from <see cref="AsyncRequestMessage{T}"/> turns this empty class into a typed
/// request/reply envelope: a sender awaits <c>WeakReferenceMessenger.Default.Send(new RequestBLEDataMessage())</c>
/// and receives a <c>List&lt;BleAdvertisement&gt;</c> back without holding a direct reference to <see cref="Worker"/>.
/// </remarks>
public class RequestBLEDataMessage : AsyncRequestMessage<List<BleAdvertisement>>
{

}
