// ============================================================================
// File: HardwareIdentificationDefinition.cs
// Role: JSON-mapped filter rules specifying which FTDI USB-to-UART dongles are
//       compatible with a protocol. Think of this like a "bouncer's guest list"
//       at the USB port: before opening a serial dongle, the app checks its
//       USB Vendor ID, Product ID, FTDI chip model, description text, and serial
//       number prefix against these rules.
// C# Keywords Used:
//   - public: Visible to other assemblies (such as device-monitoring services).
//   - sealed: Prevents inheritance from this data-model class.
//   - class: Reference type populated by System.Text.Json deserialization.
//   - new(): Target-typed constructor creating a default List&lt;string&gt;.
//   - string?: Nullable string parameter indicating null input is allowed.
// ============================================================================

using FTD2XX_NET;

namespace UARTLib.Protocols;

/// <summary>
/// Hardware identification rules consumed by <see cref="DeviceMonitorService"/> and <see cref="FtdiUartManager"/>
/// to determine which FTDI USB dongles and PnP IDs are supported by the loaded protocol.
/// </summary>
/// <remarks>
/// Empty filter lists act as wildcards (meaning no restriction for that particular criterion).
/// </remarks>
public sealed class HardwareIdentificationDefinition
{
    /// <summary>USB Vendor ID tokens required in a Windows PnP DeviceID (default "VID_0403" is FTDI).</summary>
    /// <remarks>A Plug-and-Play device ID must contain at least one of these tokens when non-empty.</remarks>
    public List<string> VendorIdTokens { get; set; } = new() { "VID_0403" };

    /// <summary>Optional USB Product ID tokens (e.g., "PID_6001"); empty means any PID is accepted.</summary>
    /// <remarks>Used to narrow detection to specific USB bridge products from a vendor.</remarks>
    public List<string> ProductIdTokens { get; set; } = new();

    /// <summary>Allowed FTDI chip model enum names (e.g., "FT_DEVICE_232R"); empty or "*" allows all.</summary>
    /// <remarks>Compared case-insensitively against <see cref="FTDI.FT_DEVICE"/> enum names.</remarks>
    public List<string> SupportedFtdiChips { get; set; } = new();

    /// <summary>If non-empty, the FTDI USB description must contain at least one of these substrings.</summary>
    /// <remarks>Useful for distinguishing branded dongles (e.g., "EnOcean") from generic FTDI cables.</remarks>
    public List<string> DescriptionContainsAny { get; set; } = new();

    /// <summary>If the FTDI USB description contains any of these substrings, the device is rejected.</summary>
    /// <remarks>Checked before <see cref="DescriptionContainsAny"/> so exclusions always take precedence.</remarks>
    public List<string> DescriptionExcludes { get; set; } = new();

    /// <summary>If non-empty, the device serial number must begin with one of these prefixes.</summary>
    /// <remarks>Matched case-insensitively using <see cref="string.StartsWith(string, StringComparison)"/>.</remarks>
    public List<string> SerialPrefixes { get; set; } = new();

    /// <summary>
    /// Checks whether a Windows Plug-and-Play (PnP) device ID string satisfies the VID and PID token filters.
    /// </summary>
    /// <remarks>
    /// Both <see cref="VendorIdTokens"/> and <see cref="ProductIdTokens"/> must match when their respective lists are non-empty.
    /// </remarks>
    /// <param name="deviceId">PnP device ID string (e.g., "USB\\VID_0403&amp;PID_6001\\...").</param>
    /// <returns><c>true</c> if the ID matches configured VID/PID filters; otherwise <c>false</c>.</returns>
    public bool IsDeviceIdSupported(string? deviceId)
    {
        // Guard clause: null or whitespace PnP IDs cannot match any hardware rule.
        if (string.IsNullOrWhiteSpace(deviceId))
            return false;

        // If VID filters exist, at least one non-empty VID token must appear in deviceId.
        if (VendorIdTokens.Count > 0 &&
            !VendorIdTokens.Any(v => !string.IsNullOrWhiteSpace(v) &&
                                     deviceId.Contains(v, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        // If PID filters exist, at least one non-empty PID token must appear in deviceId.
        if (ProductIdTokens.Count > 0 &&
            !ProductIdTokens.Any(p => !string.IsNullOrWhiteSpace(p) &&
                                      deviceId.Contains(p, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        // All configured VID/PID filters matched.
        return true;
    }

    /// <summary>
    /// Checks whether the FTDI chip type reported by the D2XX driver is supported by this protocol.
    /// </summary>
    /// <remarks>
    /// Unknown chips (<see cref="FTDI.FT_DEVICE.FT_DEVICE_UNKNOWN"/>) are always rejected.
    /// </remarks>
    /// <param name="deviceType">Chip enum value from the FTDI driver.</param>
    /// <returns><c>true</c> if supported; <c>false</c> for unknown chips or unlisted models.</returns>
    public bool IsFtdiChipSupported(FTDI.FT_DEVICE deviceType)
    {
        // Unknown chip types cannot be used safely.
        if (deviceType == FTDI.FT_DEVICE.FT_DEVICE_UNKNOWN)
            return false;

        // An empty allowlist means any known FTDI chip is allowed.
        if (SupportedFtdiChips.Count == 0)
            return true;

        // Compare the enum name against each configured chip entry or "*" wildcard.
        string name = deviceType.ToString();
        return SupportedFtdiChips.Any(c =>
            string.Equals(c, "*", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(c, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Evaluates all hardware filters (serial number, FTDI chip type, description include/exclude)
    /// against an enumerated <see cref="FtdiDeviceInfo"/> entry.
    /// </summary>
    /// <remarks>
    /// Devices without a serial number are rejected because serial numbers are used to reopen ports reliably.
    /// </remarks>
    /// <param name="info">Enumerated FTDI device metadata.</param>
    /// <returns><c>true</c> if the device passes every filter; otherwise <c>false</c>.</returns>
    public bool MatchesFtdiDevice(FtdiDeviceInfo info)
    {
        // Fail fast with ArgumentNullException if a caller passes null.
        ArgumentNullException.ThrowIfNull(info);

        // Require a non-empty serial number so devices can be reopened deterministically.
        if (string.IsNullOrWhiteSpace(info.SerialNumber))
            return false;

        // Reject unsupported or unknown FTDI chip models.
        if (!IsFtdiChipSupported(info.DeviceType))
            return false;

        // Check serial-number prefix allowlist if configured.
        if (SerialPrefixes.Count > 0 &&
            !SerialPrefixes.Any(p => !string.IsNullOrWhiteSpace(p) &&
                                     info.SerialNumber.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        // Reject if any excluded keyword is present in the USB description.
        if (DescriptionExcludes.Count > 0 &&
            DescriptionExcludes.Any(ex => !string.IsNullOrWhiteSpace(ex) &&
                                          info.Description.Contains(ex, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        // If include keywords are specified, require at least one match in the description.
        if (DescriptionContainsAny.Count > 0 &&
            !DescriptionContainsAny.Any(inc => !string.IsNullOrWhiteSpace(inc) &&
                                               info.Description.Contains(inc, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        // Every configured hardware filter passed.
        return true;
    }
}
