// ============================================================================
// File: FtdiSnifferOptions.cs
// Role in UART / EnOcean Hardware Layer:
//   Holds optional configuration overrides for FtdiUartSniffer (baud rate,
//   USB latency timer, read/write timeouts, probe retries, and RX polling
//   interval). Think of it as a "preferences card": you only fill in the
//   boxes you want to override, and any blank box automatically falls back to
//   the active ProtocolDefinition's default setting.
//
// C# Keywords Used Here:
//   - "public sealed class": A class that cannot be subclassed ("sealed").
//   - "uint?" / "byte?" / "TimeSpan?": Nullable value types where null means
//     "not specified by caller; use the protocol's default".
//   - "init": Property setter that works only during object creation
//     ("new FtdiSnifferOptions { BaudRate = 57600 }") and is immutable afterward.
//   - "??": Null-coalescing operator returning the left side if non-null, or
//     the fallback value on the right side.
// ============================================================================

using UARTLib.Protocols;

namespace UARTLib;

/// <summary>
/// Configuration options for <see cref="FtdiUartSniffer"/>.
/// Unset properties fall back to the active <see cref="ProtocolDefinition"/>'s UART settings.
/// Uses <c>init</c> accessors so options can be set at creation time without mutating later.
/// </summary>
/// <remarks>
/// Nullable backing fields distinguish between "left unset by the caller" and "explicitly configured",
/// allowing <see cref="FtdiUartSniffer"/> to honor <see cref="ProtocolDefinition"/> defaults unless overridden.
/// </remarks>
public sealed class FtdiSnifferOptions
{
    // Nullable backing fields ("uint?", "byte?", etc.): null means "caller did not override; use protocol default".
    private uint? _baudRate;
    private byte? _latencyMs;
    private uint? _readTimeoutMs;
    private uint? _writeTimeoutMs;
    private TimeSpan? _probeTimeout;
    private TimeSpan? _defaultCommandTimeout;
    private int? _probeRetries;
    private int? _pollIntervalMs;

    /// <summary>Serial baud rate override (bits per second); defaults to EnOcean 57600 when read directly.</summary>
    public uint BaudRate
    {
        // "??" returns _baudRate if it has a value, or the fallback default if _baudRate is null.
        get => _baudRate ?? EnOceanConstants.DefaultBaudRate;
        init => _baudRate = value;
    }

    /// <summary>FTDI USB latency timer in milliseconds (1..255).</summary>
    public byte LatencyMs
    {
        get => _latencyMs ?? EnOceanConstants.DefaultLatencyMs;
        init => _latencyMs = value;
    }

    /// <summary>FTDI driver read timeout in milliseconds.</summary>
    public uint ReadTimeoutMs
    {
        get => _readTimeoutMs ?? EnOceanConstants.DefaultReadTimeoutMs;
        init => _readTimeoutMs = value;
    }

    /// <summary>FTDI driver write timeout in milliseconds.</summary>
    public uint WriteTimeoutMs
    {
        get => _writeTimeoutMs ?? EnOceanConstants.DefaultWriteTimeoutMs;
        init => _writeTimeoutMs = value;
    }

    /// <summary>Maximum wait per attempt when probing a device during open.</summary>
    public TimeSpan ProbeTimeout
    {
        get => _probeTimeout ?? TimeSpan.FromMilliseconds(600);
        init => _probeTimeout = value;
    }

    /// <summary>Default timeout when awaiting a command response.</summary>
    public TimeSpan DefaultCommandTimeout
    {
        get => _defaultCommandTimeout ?? TimeSpan.FromMilliseconds(1000);
        init => _defaultCommandTimeout = value;
    }

    /// <summary>Number of attempts per probe step before giving up.</summary>
    public int ProbeRetries
    {
        get => _probeRetries ?? 2;
        init => _probeRetries = value;
    }

    /// <summary>Sleep interval in milliseconds between background RX polls when no bytes are waiting.</summary>
    public int PollIntervalMs
    {
        get => _pollIntervalMs ?? 1;
        init => _pollIntervalMs = value;
    }

    // Internal properties expose the raw nullable overrides so FtdiUartSniffer can distinguish
    // "explicitly set by caller" from "use active ProtocolDefinition's value".
    internal uint? ExplicitBaudRate => _baudRate;
    internal byte? ExplicitLatencyMs => _latencyMs;
    internal uint? ExplicitReadTimeoutMs => _readTimeoutMs;
    internal uint? ExplicitWriteTimeoutMs => _writeTimeoutMs;
    internal TimeSpan? ExplicitProbeTimeout => _probeTimeout;
    internal TimeSpan? ExplicitDefaultCommandTimeout => _defaultCommandTimeout;
    internal int? ExplicitProbeRetries => _probeRetries;
    internal int? ExplicitPollIntervalMs => _pollIntervalMs;
}
