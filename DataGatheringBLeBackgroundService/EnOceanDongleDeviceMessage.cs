// ============================================================================
// File: DataGatheringBLeBackgroundService/EnOceanDongleDeviceMessage.cs
// Purpose: Defines the internal EnOceanDongleDeviceMessage messenger type,
//          which acts like an internal inter-office request slip carrying a
//          list of connected EnOcean USB dongles between decoupled services.
// Solution Role: Used with CommunityToolkit.Mvvm.Messaging so components inside
//                DataGatheringBLeBackgroundService can exchange dongle lists
//                without direct object references.
// C# Keywords: using, namespace, internal, class, inheritance (: RequestMessage&lt;T&gt;),
//              List&lt;T&gt;, expression-bodied constructor (=&gt;).
// ============================================================================

using CommunityToolkit.Mvvm.Messaging.Messages;
using UARTLib;

namespace DataGatheringBLeBackgroundService;

/// <summary>
/// MVVM Toolkit request message carrying a <c>List&lt;EnOceanDongleDevice&gt;</c>
/// (generic list of connected EnOcean USB dongles) between decoupled services.
/// </summary>
/// <remarks>
/// Marked <c>internal</c> so only classes inside the <c>DataGatheringBLeBackgroundService</c>
/// assembly can send or handle this message type.
/// </remarks>
internal class EnOceanDongleDeviceMessage : RequestMessage<List<EnOceanDongleDevice>>
{
    /// <summary>
    /// Gets or sets the list of connected EnOcean dongle devices.
    /// </summary>
    public List<EnOceanDongleDevice> Connections { get; set; }

    /// <summary>
    /// Initializes a new <see cref="EnOceanDongleDeviceMessage"/> with the given dongle list.
    /// </summary>
    /// <param name="connections">The list of EnOcean dongle devices.</param>
    public EnOceanDongleDeviceMessage(List<EnOceanDongleDevice> connections) => Connections = connections;
}
