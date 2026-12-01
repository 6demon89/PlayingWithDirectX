// ============================================================================
// File: UartTransportDefinition.cs
// Role: JSON-mapped serial port (UART) configuration settings plus computed
//       helper properties that translate friendly JSON strings (like "Even"
//       or "RTS_CTS") into low-level FTDI D2XX driver constants.
//       Think of this like configuring a walkie-talkie: both sides must agree
//       on speed (baud rate), bit format (8N1), and handshaking before talking.
// C# Keywords Used:
//   - public: Accessible to transport managers and JSON deserializers.
//   - sealed: Prevents subclassing.
//   - uint / byte / ushort / int: Fixed-width unsigned and signed integers matching
//     the exact numeric types expected by the FTDI D2XX native wrapper.
//   - [JsonIgnore]: Attribute telling System.Text.Json to skip computed properties.
//   - switch expression (=> ... switch { ... }): Concise C# pattern-matching
//     lookup that maps normalized strings to FTDI constants.
// ============================================================================

using System.Text.Json.Serialization;
using FTD2XX_NET;

namespace UARTLib.Protocols;

/// <summary>
/// Serial port (UART) configuration settings plus computed helpers that translate JSON strings
/// into constants expected by the FTDI D2XX driver.
/// </summary>
/// <remarks>
/// Maps to the <c>communication.uart</c> object in a <c>.protocol.json</c> file.
/// </remarks>
public sealed class UartTransportDefinition
{
    /// <summary>Symbol rate in bits per second (e.g., 57600 for EnOcean ESP3, 115200 for many AT modems).</summary>
    /// <remarks>Defaults to <c>57600</c> bps.</remarks>
    public uint BaudRate { get; set; } = 57600;

    /// <summary>Number of data bits per serial character (typically 8, or 7).</summary>
    /// <remarks>Converted to an FTDI constant via <see cref="FtdiDataBits"/>.</remarks>
    public byte DataBits { get; set; } = 8;

    /// <summary>Number of stop bits after each serial character (1 or 2).</summary>
    /// <remarks>Converted to an FTDI constant via <see cref="FtdiStopBits"/>.</remarks>
    public byte StopBits { get; set; } = 1;

    /// <summary>Error-checking bit mode: "None", "Odd", "Even", "Mark", or "Space".</summary>
    /// <remarks>Converted to an FTDI parity constant via <see cref="FtdiParity"/>.</remarks>
    public string Parity { get; set; } = "None";

    /// <summary>Flow-control handshake mode: "None", "RTS_CTS", "DTR_DSR", or "XON_XOFF".</summary>
    /// <remarks>Converted to an FTDI flow-control constant via <see cref="FtdiFlowControl"/>.</remarks>
    public string FlowControl { get; set; } = "None";

    /// <summary>Software flow-control XON ("resume") byte when FlowControl is XON_XOFF.</summary>
    /// <remarks>Defaults to ASCII DC1 (<c>0x11</c>).</remarks>
    public byte XonChar { get; set; } = 0x11;

    /// <summary>Software flow-control XOFF ("pause") byte when FlowControl is XON_XOFF.</summary>
    /// <remarks>Defaults to ASCII DC3 (<c>0x13</c>).</remarks>
    public byte XoffChar { get; set; } = 0x13;

    /// <summary>FTDI USB receive-buffer flush timer in milliseconds (lower = snappier responses).</summary>
    /// <remarks>Defaults to <c>2</c> ms to keep serial packet latency low.</remarks>
    public byte LatencyMs { get; set; } = 2;

    /// <summary>FTDI driver read timeout in milliseconds.</summary>
    /// <remarks>Applied when configuring D2XX timeouts on an opened port.</remarks>
    public uint ReadTimeoutMs { get; set; } = 200;

    /// <summary>FTDI driver write timeout in milliseconds.</summary>
    /// <remarks>Applied when configuring D2XX timeouts on an opened port.</remarks>
    public uint WriteTimeoutMs { get; set; } = 200;

    /// <summary>Default timeout in milliseconds when waiting for a startup probe reply.</summary>
    /// <remarks>Individual <see cref="ProbeStepDefinition.TimeoutMs"/> values override this default.</remarks>
    public int ProbeTimeoutMs { get; set; } = 600;

    /// <summary>Default timeout in milliseconds when waiting for a command reply.</summary>
    /// <remarks>Used when a command does not specify its own timeout.</remarks>
    public int DefaultCommandTimeoutMs { get; set; } = 1000;

    /// <summary>How many times to retry a probe before considering the device unsupported.</summary>
    /// <remarks>Individual <see cref="ProbeStepDefinition.Retries"/> values override this default.</remarks>
    public int ProbeRetries { get; set; } = 2;

    /// <summary>Sleep interval in milliseconds between USB RX buffer polls.</summary>
    /// <remarks>Controls how frequently the background reader thread checks for new bytes.</remarks>
    public int PollIntervalMs { get; set; } = 1;

    /// <summary>
    /// Translates <see cref="DataBits"/> into the FTDI D2XX constant.
    /// </summary>
    /// <remarks>
    /// <c>[JsonIgnore]</c> tells <c>System.Text.Json</c> not to read or write this computed property in JSON.
    /// Any value other than <c>7</c> maps to 8 data bits.
    /// </remarks>
    [JsonIgnore]
    public byte FtdiDataBits => DataBits == 7 ? FTDI.FT_DATA_BITS.FT_BITS_7 : FTDI.FT_DATA_BITS.FT_BITS_8;

    /// <summary>
    /// Translates <see cref="StopBits"/> into the FTDI D2XX stop-bits constant.
    /// </summary>
    /// <remarks>
    /// Any value other than <c>2</c> maps to 1 stop bit.
    /// </remarks>
    [JsonIgnore]
    public byte FtdiStopBits => StopBits == 2 ? FTDI.FT_STOP_BITS.FT_STOP_BITS_2 : FTDI.FT_STOP_BITS.FT_STOP_BITS_1;

    /// <summary>
    /// Translates the <see cref="Parity"/> text string into the FTDI D2XX parity constant.
    /// </summary>
    /// <remarks>
    /// Trims whitespace and normalizes to uppercase before matching; unrecognized strings default to no parity.
    /// </remarks>
    [JsonIgnore]
    public byte FtdiParity => Parity.Trim().ToUpperInvariant() switch
    {
        "ODD" => FTDI.FT_PARITY.FT_PARITY_ODD,
        "EVEN" => FTDI.FT_PARITY.FT_PARITY_EVEN,
        "MARK" => FTDI.FT_PARITY.FT_PARITY_MARK,
        "SPACE" => FTDI.FT_PARITY.FT_PARITY_SPACE,
        _ => FTDI.FT_PARITY.FT_PARITY_NONE
    };

    /// <summary>
    /// Translates the <see cref="FlowControl"/> text string into the FTDI D2XX flow-control constant.
    /// </summary>
    /// <remarks>
    /// Accepts both underscore and compact forms (such as <c>"RTS_CTS"</c> or <c>"RTSCTS"</c>); unrecognized strings default to no flow control.
    /// </remarks>
    [JsonIgnore]
    public ushort FtdiFlowControl => FlowControl.Trim().ToUpperInvariant() switch
    {
        "RTS_CTS" or "RTSCTS" => FTDI.FT_FLOW_CONTROL.FT_FLOW_RTS_CTS,
        "DTR_DSR" or "DTRDSR" => FTDI.FT_FLOW_CONTROL.FT_FLOW_DTR_DSR,
        "XON_XOFF" or "XONXOFF" => FTDI.FT_FLOW_CONTROL.FT_FLOW_XON_XOFF,
        _ => FTDI.FT_FLOW_CONTROL.FT_FLOW_NONE
    };
}
