// ============================================================================
// File: FTDIDevice.cs
// Purpose: Defines the database entity representing a USB/serial FTDI gateway
//          hardware device (such as an EnOcean USB 300 dongle) used to receive
//          UART serial frames.
// Solution Role: Mapped to the "FTDIDevices" table in SQLite via DataStorage.
//                Holds device metadata and a one-to-many navigation collection
//                linking each hardware dongle to all UartData frames it captured.
// ============================================================================

namespace DataGathering.DataContext;

/// <summary>
/// Represents a physical FTDI USB-to-serial receiver device tracked in the SQLite database.
/// Each <c>FTDIDevice</c> row can be linked to many <c>UartData</c> rows (a one-to-many relationship).
/// </summary>
public class FTDIDevice
{
    /// <summary>
    /// Gets or sets the auto-incrementing database primary key for this FTDI device record.
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// Gets or sets the hardware serial number burned into the FTDI chip (for example, &quot;FT4X12AB&quot;),
    /// used to match incoming serial streams back to the same device record across restarts.
    /// </summary>
    public string SerialNumber { get; set; }

    /// <summary>
    /// Gets or sets the firmware application name reported by the attached radio module (for example, &quot;EO3000I_API&quot;).
    /// Initialized to <c>string.Empty</c> so the property always starts with a valid non-null string.
    /// </summary>
    public string AppName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the radio operating frequency reported by the module (for example, &quot;868 MHz&quot;).
    /// </summary>
    public string Frequency { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the firmware version string reported by the attached radio module.
    /// </summary>
    public string AppVersion { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the unique EnOcean EURID (chip ID) of the receiver hardware.
    /// </summary>
    public string EurID { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the collection of UART frames received by this device.
    /// In Entity Framework Core, this is a &quot;navigation property&quot; representing the &quot;many&quot; side
    /// of the one-to-many relationship with <c>UartData</c>. <c>new()</c> initializes an empty list using C# target-typed syntax.
    /// </summary>
    public List<UartData> Data { get; set; } = new();

    /// <summary>
    /// Returns a readable one-line description of this FTDI device and how many UART records are loaded on it.
    /// </summary>
    /// <returns>A tab-separated summary string for logging or debugger inspection.</returns>
    public override string ToString()
    {
        // Format all device metadata properties and the count of currently loaded UartData items into one line.
        return $"Id:{Id}\tSerial:{SerialNumber}\tAppName:{AppName}\tFreq:{Frequency}\t" +
            $"AppVer:{AppVersion}\tEurID:{EurID}\tUartDataCount:{Data.Count}";
    }

}
