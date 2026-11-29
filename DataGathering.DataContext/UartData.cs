// ============================================================================
// File: UartData.cs
// Purpose: Defines the database entity for a single raw UART (serial) frame
//          received from an FTDI-connected EnOcean radio receiver.
// Solution Role: Mapped to the "UartDatas" table in SQLite via DataStorage.
//                Each UartData row belongs to one FTDIDevice (linked via the
//                FTDIDeviceId foreign key) and stores the raw packet bytes
//                plus the timestamp when they arrived.
// ============================================================================

using System.Runtime.InteropServices;

namespace DataGathering.DataContext;

/// <summary>
/// Represents a single raw UART serial data frame stored in the SQLite &quot;UartDatas&quot; table.
/// </summary>
public class UartData
{
    /// <summary>
    /// Gets or sets the auto-incrementing database primary key for this UART frame record.
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// Gets or sets the raw binary bytes received over the UART serial port.
    /// The <c>byte[]?</c> type allows <c>null</c> if a row has no payload bytes.
    /// </summary>
    public byte[]? RawData { get; set; }

    /// <summary>
    /// Gets or sets the date and time when this UART frame was received.
    /// Defaults to <c>DateTime.Now</c> when the object is constructed.
    /// </summary>
    public DateTime RecievedAt { get; set; } = DateTime.Now;

    /// <summary>
    /// Gets or sets the foreign key pointing to the <c>Id</c> of the <c>FTDIDevice</c> that captured this frame.
    /// </summary>
    public int FTDIDeviceId { get; set; }

    /// <summary>
    /// Gets or sets the navigation property pointing to the parent <c>FTDIDevice</c> entity.
    /// EF Core can populate this automatically when querying with <c>.Include(u =&gt; u.FTDIDevice)</c>.
    /// </summary>
    public FTDIDevice FTDIDevice { get; set; }

    /// <summary>
    /// Formats this UART frame as a readable summary string, converting the raw bytes to hexadecimal text.
    /// </summary>
    /// <returns>A summary string with the record ID, timestamp, hex payload (or &quot;No Data&quot;), and parent FTDI ID.</returns>
    public override string ToString()
    {
        // Use the ternary operator (condition ? valueIfTrue : valueIfFalse) to safely handle a null RawData array:
        // if RawData is null, display "No Data"; otherwise convert the bytes to an uppercase hex string.
        var _ = RawData is null? "No Data": Convert.ToHexString(RawData);
        // Combine all fields into a single formatted string using string interpolation ($"...").
        return $"ID:{Id}\tRecievedAt:{RecievedAt}\tData:{_}" +
            $"FTDIID:{FTDIDeviceId}";
    }
}
