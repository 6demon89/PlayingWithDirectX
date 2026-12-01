// ============================================================================
// File: Erp1PresetItem.cs
// Role in WPF MVVM Architecture:
//   Defines the Erp1PresetItem record, holding a single pre-configured ERP1
//   radio transmit preset (such as "Rocker Switch AI Pressed") shown in the
//   Transmit Studio quick-pick dropdown.
// C# keywords used:
//   - "public sealed record": defines a lightweight, immutable reference type
//     whose constructor parameters automatically become read-only properties.
// ============================================================================

namespace DataGathering.WPF.ViewModels;

/// <summary>
/// Immutable <c>record</c> holding a pre-configured ERP1 transmit preset shown in the TX quick-pick list.
/// </summary>
/// <remarks>
/// Picking an <see cref="Erp1PresetItem"/> fills the RORG, payload hex, status byte, and EEP fields
/// in the Transmit Studio in one click.
/// </remarks>
/// <param name="Name">Display label for the preset in the dropdown.</param>
/// <param name="Rorg">EnOcean RORG byte (e.g., 0xF6 for RPS rocker, 0xA5 for 4BS sensor).</param>
/// <param name="PayloadHex">Hexadecimal payload bytes matching the chosen RORG/EEP.</param>
/// <param name="Status">ESP3/ERP1 status byte (encodes T21/NU flags and repeater count).</param>
/// <param name="ProfileId">Associated EEP profile ID for documentation/context.</param>
public sealed record Erp1PresetItem(string Name, byte Rorg, string PayloadHex, byte Status, string ProfileId);
