// ============================================================================
// File: DataGathering/Interface/IBLEService.cs
// Purpose: Defines the IBLEService marker interface, reserved as a future
//          cross-platform contract for Bluetooth Low Energy (BLE) service
//          implementations in the MAUI app.
// Solution Role: Lives in DataGathering.Interface alongside IAlertService and
//                INavigationService as a clean extension point for BLE abstractions.
// C# Keywords: using, namespace, public, interface.
// ============================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DataGathering.Interface;

/// <summary>
/// Marker interface reserved for future cross-platform Bluetooth Low Energy (BLE) service abstractions.
/// </summary>
/// <remarks>
/// Think of a marker <c>interface</c> as a reserved blueprint folder: it defines no members yet,
/// allowing Dependency Injection or platform services to adopt a shared contract later.
/// </remarks>
public interface IBLEService
{

}
