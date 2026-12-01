// ============================================================================
// File: FakeEnOceanFtdiDevice.cs
// Role in UART / EnOcean Hardware Test Layer:
//   An in-memory fake IFtdiDevice that simulates one physical EnOcean USB
//   dongle's FTDI chip and ESP3 firmware without needing real USB hardware.
//   Think of it as a "flight simulator for an EnOcean USB stick": when the
//   host driver writes raw ESP3 bytes via Write(...), an internal
//   Esp3ParserContext parses them and automatically queues realistic ESP3
//   replies (CO_RD_VERSION, CO_RD_FREQUENCY_INFO, CO_RD_IDBASE, radio ACKs)
//   into the RX buffer for Read(...) to pick up—plus fault-injection knobs to
//   test timeouts, partial transfers, and USB disconnects.
//
// C# Keywords Used Here:
//   - "internal sealed class FakeEnOceanFtdiDevice : IFtdiDevice": Implements
//     the IFtdiDevice contract for test assemblies only ("internal") and
//     cannot be subclassed ("sealed").
//   - "lock (_rxLock)": Thread-safety mutual-exclusion guard protecting _rxBuffer
//     while background RX threads read and test threads inject packets.
//   - "Func<Esp3Packet, byte[]?>?": Nullable delegate callback allowing tests
//     to supply custom raw firmware replies for specific packets.
// ============================================================================

using System.Text;
using FTD2XX_NET;
using UARTLib;

namespace UARTLib.Tests;

/// <summary>
/// In-memory fake implementation of <see cref="IFtdiDevice"/> that mimics an EnOcean USB
/// dongle's FTDI chip and ESP3 firmware without real USB hardware.
/// </summary>
/// <remarks>
/// Bytes written by the driver via <see cref="Write"/> are parsed by an internal
/// <see cref="Esp3ParserContext"/>; valid commands automatically enqueue realistic ESP3
/// responses into the RX buffer for <see cref="Read"/> to consume.
/// </remarks>
internal sealed class FakeEnOceanFtdiDevice : IFtdiDevice
{
    // `readonly` fields can only be assigned during declaration or in the constructor.
    private readonly object _rxLock = new();
    private readonly Queue<byte> _rxBuffer = new();
    private readonly Esp3ParserContext _txParser = new();

    /// <summary>Hardware identity and capabilities simulated by this fake device.</summary>
    public FakeEnOceanProfile Profile { get; }
    /// <summary>Every raw byte slice written to this device by the host driver.</summary>
    public List<byte[]> TransmittedWrites { get; } = new();
    /// <summary>Every complete ESP3 packet successfully parsed from host writes.</summary>
    public List<Esp3Packet> ReceivedCommandsOnDevice { get; } = new();

    // `{ get; private set; }` exposes read-only status externally while letting this class update it internally.

    /// <summary>Whether the fake FTDI handle is currently open.</summary>
    public bool IsOpen { get; private set; }
    /// <summary>Number of times <see cref="Close"/> has been called.</summary>
    public int CloseCount { get; private set; }
    /// <summary>Number of times <see cref="ResetDevice"/> has been called.</summary>
    public int ResetCount { get; private set; }
    /// <summary>Number of times <see cref="Purge"/> has been called.</summary>
    public int PurgeCount { get; private set; }
    /// <summary>Last baud rate configured via <see cref="SetBaudRate"/>.</summary>
    public uint ConfiguredBaudRate { get; private set; }
    /// <summary>Last data-bits setting configured via <see cref="SetDataCharacteristics"/>.</summary>
    public byte ConfiguredDataBits { get; private set; }
    /// <summary>Last stop-bits setting configured via <see cref="SetDataCharacteristics"/>.</summary>
    public byte ConfiguredStopBits { get; private set; }
    /// <summary>Last parity setting configured via <see cref="SetDataCharacteristics"/>.</summary>
    public byte ConfiguredParity { get; private set; }
    /// <summary>Last flow-control mode configured via <see cref="SetFlowControl"/>.</summary>
    public ushort ConfiguredFlowControl { get; private set; }
    /// <summary>Last FTDI USB latency timer value configured via <see cref="SetLatency"/>.</summary>
    public byte ConfiguredLatency { get; private set; }
    /// <summary>Last read timeout (ms) configured via <see cref="SetTimeouts"/>.</summary>
    public uint ConfiguredReadTimeout { get; private set; }
    /// <summary>Last write timeout (ms) configured via <see cref="SetTimeouts"/>.</summary>
    public uint ConfiguredWriteTimeout { get; private set; }

    // Fault-injection knobs below let tests simulate hardware errors, partial transfers, and dropped replies.

    /// <summary>Status code returned by Open* calls (defaults to FT_OK).</summary>
    public FTDI.FT_STATUS OpenStatus { get; set; } = FTDI.FT_STATUS.FT_OK;
    /// <summary>Status code returned by <see cref="SetBaudRate"/>.</summary>
    public FTDI.FT_STATUS SetBaudRateStatus { get; set; } = FTDI.FT_STATUS.FT_OK;
    /// <summary>Status code returned by <see cref="SetDataCharacteristics"/>.</summary>
    public FTDI.FT_STATUS SetDataCharacteristicsStatus { get; set; } = FTDI.FT_STATUS.FT_OK;
    /// <summary>Status code returned by <see cref="SetFlowControl"/>.</summary>
    public FTDI.FT_STATUS SetFlowControlStatus { get; set; } = FTDI.FT_STATUS.FT_OK;
    /// <summary>Status code returned by <see cref="GetRxBytesAvailable"/> (set to FT_IO_ERROR to simulate USB unplug).</summary>
    public FTDI.FT_STATUS NextGetRxStatus { get; set; } = FTDI.FT_STATUS.FT_OK;
    /// <summary>Status code returned by <see cref="Read"/>.</summary>
    public FTDI.FT_STATUS NextReadStatus { get; set; } = FTDI.FT_STATUS.FT_OK;
    /// <summary>Status code returned by <see cref="Write"/>.</summary>
    public FTDI.FT_STATUS NextWriteStatus { get; set; } = FTDI.FT_STATUS.FT_OK;
    /// <summary>When true, <see cref="Write"/> returns FT_OK but writes 0 bytes (stalled USB pipe).</summary>
    public bool SimulateZeroBytesWritten { get; set; }
    /// <summary>Caps how many bytes each <see cref="Write"/> call accepts, testing partial write loops.</summary>
    public int MaxBytesPerWrite { get; set; } = int.MaxValue;
    /// <summary>Caps how many bytes each <see cref="Read"/> call returns, testing fragmented packet reassembly.</summary>
    public int MaxBytesPerRead { get; set; } = int.MaxValue;
    /// <summary>Drops responses for the first N commands to test retry logic.</summary>
    public int DropFirstNCommands { get; set; }
    /// <summary>When true, suppresses all automatic firmware replies to test timeout handling.</summary>
    public bool SuppressResponses { get; set; }
    /// <summary>Optional callback (<c>Func&lt;Esp3Packet, byte[]?&gt;?</c>) allowing tests to return custom raw response bytes.</summary>
    public Func<Esp3Packet, byte[]?>? CustomResponseFactory { get; set; }

    private int _commandCounter;

    /// <summary>
    /// Creates a new fake EnOcean FTDI device using the supplied profile, or <see cref="FakeEnOceanProfile.Usb515"/>
    /// if <paramref name="profile"/> is null (<c>??</c> is the null-coalescing operator).
    /// </summary>
    /// <param name="profile">Optional simulated dongle profile.</param>
    public FakeEnOceanFtdiDevice(FakeEnOceanProfile? profile = null)
    {
        // Use the supplied profile or fall back to a default USB 515 profile, then subscribe to parsed TX commands.
        Profile = profile ?? FakeEnOceanProfile.Usb515();
        _txParser.PacketReceived += OnDeviceReceivedEsp3Packet;
    }

    /// <summary>Enqueues raw bytes into the simulated RX buffer as if received over UART from the dongle.</summary>
    /// <param name="bytes">Raw wire bytes to enqueue.</param>
    public void InjectRxBytes(byte[] bytes)
    {
        // Guard the shared RX queue with _rxLock while pushing simulated incoming bytes.
        lock (_rxLock)
        {
            foreach (var b in bytes)
                _rxBuffer.Enqueue(b);
        }
    }

    /// <summary>Serializes an <see cref="Esp3Packet"/> to wire bytes and injects it into the simulated RX buffer.</summary>
    /// <param name="packet">The ESP3 packet to simulate arriving from the dongle.</param>
    public void InjectRxPacket(Esp3Packet packet) => InjectRxBytes(packet.ToBytes());

    /// <summary>Simulates opening the FTDI device by matching its USB serial number.</summary>
    /// <param name="serialNumber">The target FTDI serial number.</param>
    /// <returns><see cref="OpenStatus"/> if non-OK, <see cref="FTDI.FT_STATUS.FT_DEVICE_NOT_FOUND"/> on mismatch, or <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS OpenBySerialNumber(string serialNumber)
    {
        // Honor injected open errors first, then check serial number match case-insensitively.
        if (OpenStatus != FTDI.FT_STATUS.FT_OK)
            return OpenStatus;

        if (!string.Equals(serialNumber, Profile.SerialNumber, StringComparison.OrdinalIgnoreCase))
            return FTDI.FT_STATUS.FT_DEVICE_NOT_FOUND;

        IsOpen = true;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Simulates opening the FTDI device by OS enumeration index.</summary>
    /// <param name="index">Zero-based device index.</param>
    /// <returns><see cref="OpenStatus"/> if non-OK; otherwise <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS OpenByIndex(uint index)
    {
        // Honor injected open failure before marking the fake handle open.
        if (OpenStatus != FTDI.FT_STATUS.FT_OK)
            return OpenStatus;

        IsOpen = true;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Simulates opening the FTDI device by USB hub location ID.</summary>
    /// <param name="location">Windows USB port location identifier.</param>
    /// <returns><see cref="OpenStatus"/> if non-OK; otherwise <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS OpenByLocation(uint location)
    {
        // Honor injected open failure before marking the fake handle open.
        if (OpenStatus != FTDI.FT_STATUS.FT_OK)
            return OpenStatus;

        IsOpen = true;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Marks the device closed and increments <see cref="CloseCount"/>.</summary>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS Close()
    {
        // Mark the fake handle closed and increment the close counter for test assertions.
        IsOpen = false;
        CloseCount++;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Records a device reset call.</summary>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS ResetDevice()
    {
        // Increment reset count so tests can verify reset sequences.
        ResetCount++;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Records a buffer purge and clears queued RX bytes if <c>FT_PURGE_RX</c> bit is set.</summary>
    /// <param name="mask">FTDI purge mask selecting RX and/or TX buffers.</param>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS Purge(uint mask)
    {
        // Count the purge call and clear pending RX bytes if the RX purge flag is present.
        PurgeCount++;
        if ((mask & FTDI.FT_PURGE.FT_PURGE_RX) != 0)
        {
            lock (_rxLock)
                _rxBuffer.Clear();
        }
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Records the requested baud rate unless <see cref="SetBaudRateStatus"/> injects an error.</summary>
    /// <param name="baudRate">Target UART baud rate in bits per second.</param>
    /// <returns><see cref="SetBaudRateStatus"/>.</returns>
    public FTDI.FT_STATUS SetBaudRate(uint baudRate)
    {
        // Return injected error if configured; otherwise record the baud rate.
        if (SetBaudRateStatus != FTDI.FT_STATUS.FT_OK)
            return SetBaudRateStatus;
        ConfiguredBaudRate = baudRate;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Records 8N1/data framing parameters unless <see cref="SetDataCharacteristicsStatus"/> injects an error.</summary>
    /// <param name="dataBits">Number of data bits per byte.</param>
    /// <param name="stopBits">Stop bits constant.</param>
    /// <param name="parity">Parity mode constant.</param>
    /// <returns><see cref="SetDataCharacteristicsStatus"/>.</returns>
    public FTDI.FT_STATUS SetDataCharacteristics(byte dataBits, byte stopBits, byte parity)
    {
        // Return injected error if configured; otherwise record framing parameters.
        if (SetDataCharacteristicsStatus != FTDI.FT_STATUS.FT_OK)
            return SetDataCharacteristicsStatus;
        ConfiguredDataBits = dataBits;
        ConfiguredStopBits = stopBits;
        ConfiguredParity = parity;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Records UART flow-control mode unless <see cref="SetFlowControlStatus"/> injects an error.</summary>
    /// <param name="flowControl">Flow-control mode constant.</param>
    /// <param name="xon">XON character.</param>
    /// <param name="xoff">XOFF character.</param>
    /// <returns><see cref="SetFlowControlStatus"/>.</returns>
    public FTDI.FT_STATUS SetFlowControl(ushort flowControl, byte xon, byte xoff)
    {
        // Return injected error if configured; otherwise record the flow-control mode.
        if (SetFlowControlStatus != FTDI.FT_STATUS.FT_OK)
            return SetFlowControlStatus;
        ConfiguredFlowControl = flowControl;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Records read and write timeouts configured by the driver.</summary>
    /// <param name="readTimeout">Read timeout in milliseconds.</param>
    /// <param name="writeTimeout">Write timeout in milliseconds.</param>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS SetTimeouts(uint readTimeout, uint writeTimeout)
    {
        // Capture both timeouts for test verification.
        ConfiguredReadTimeout = readTimeout;
        ConfiguredWriteTimeout = writeTimeout;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Records the FTDI USB latency timer in milliseconds.</summary>
    /// <param name="latency">Latency timer in milliseconds.</param>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS SetLatency(byte latency)
    {
        // Save the configured USB latency timer.
        ConfiguredLatency = latency;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Returns the simulated FTDI serial number via an <see langword="out"/> parameter.</summary>
    /// <param name="serialNumber">Receives <see cref="FakeEnOceanProfile.SerialNumber"/>.</param>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS GetSerialNumber(out string serialNumber)
    {
        // Populate the out parameter from the simulated profile.
        serialNumber = Profile.SerialNumber;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Returns the simulated FTDI USB description via an <see langword="out"/> parameter.</summary>
    /// <param name="description">Receives <see cref="FakeEnOceanProfile.FtdiDescription"/>.</param>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS GetDescription(out string description)
    {
        // Populate the out parameter from the simulated profile.
        description = Profile.FtdiDescription;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Returns the simulated FTDI chip type via a <see langword="ref"/> parameter.</summary>
    /// <param name="deviceType">Updated with <see cref="FakeEnOceanProfile.DeviceType"/>.</param>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS GetDeviceType(ref FTDI.FT_DEVICE deviceType)
    {
        // Assign the simulated silicon chip family to the caller's ref variable.
        deviceType = Profile.DeviceType;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Reports how many unread bytes are currently waiting in the simulated RX queue.</summary>
    /// <param name="rxQueue">Updated with the number of queued RX bytes.</param>
    /// <returns><see cref="NextGetRxStatus"/>.</returns>
    public FTDI.FT_STATUS GetRxBytesAvailable(ref uint rxQueue)
    {
        // Return injected status error (such as FT_IO_ERROR) if configured; otherwise count _rxBuffer under lock.
        if (NextGetRxStatus != FTDI.FT_STATUS.FT_OK)
            return NextGetRxStatus;

        lock (_rxLock)
            rxQueue = (uint)_rxBuffer.Count;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Reports zero pending TX bytes (writes complete immediately in the fake).</summary>
    /// <param name="txQueue">Updated with <c>0</c>.</param>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS GetTxBytesWaiting(ref uint txQueue)
    {
        // Simulated writes are synchronous, so no TX bytes remain queued.
        txQueue = 0;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Reads up to <paramref name="numBytesToRead"/> (capped by <see cref="MaxBytesPerRead"/>) from the RX queue.</summary>
    /// <param name="dataBuffer">Destination buffer to fill.</param>
    /// <param name="numBytesToRead">Maximum bytes requested by the caller.</param>
    /// <param name="numBytesRead">Updated with actual bytes dequeued.</param>
    /// <returns><see cref="NextReadStatus"/>.</returns>
    public FTDI.FT_STATUS Read(byte[] dataBuffer, uint numBytesToRead, ref uint numBytesRead)
    {
        // Return injected read error if set; otherwise dequeue up to min(requested, available, MaxBytesPerRead).
        if (NextReadStatus != FTDI.FT_STATUS.FT_OK)
            return NextReadStatus;

        lock (_rxLock)
        {
            int count = (int)Math.Min(Math.Min(numBytesToRead, (uint)_rxBuffer.Count), (uint)MaxBytesPerRead);
            for (int i = 0; i < count; i++)
                dataBuffer[i] = _rxBuffer.Dequeue();
            numBytesRead = (uint)count;
        }
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>
    /// Accepts up to <see cref="MaxBytesPerWrite"/> bytes from the host, logs them in
    /// <see cref="TransmittedWrites"/>, and feeds them into the device-side ESP3 parser.
    /// </summary>
    /// <param name="dataBuffer">Source buffer containing outgoing bytes.</param>
    /// <param name="numBytesToWrite">Number of bytes from <paramref name="dataBuffer"/> to send.</param>
    /// <param name="numBytesWritten">Updated with actual bytes accepted.</param>
    /// <returns><see cref="NextWriteStatus"/>.</returns>
    public FTDI.FT_STATUS Write(byte[] dataBuffer, int numBytesToWrite, ref uint numBytesWritten)
    {
        // Honor injected write errors or simulated stalled-pipe (0-byte write) behavior.
        if (NextWriteStatus != FTDI.FT_STATUS.FT_OK)
            return NextWriteStatus;

        if (SimulateZeroBytesWritten)
        {
            numBytesWritten = 0;
            return FTDI.FT_STATUS.FT_OK;
        }

        // Copy only `count` bytes so tests with MaxBytesPerWrite verify driver chunking loops.
        int count = Math.Min(numBytesToWrite, MaxBytesPerWrite);
        var slice = new byte[count];
        Buffer.BlockCopy(dataBuffer, 0, slice, 0, count);
        TransmittedWrites.Add(slice);
        numBytesWritten = (uint)count;

        // Feed written bytes into the simulated firmware parser; complete commands trigger OnDeviceReceivedEsp3Packet.
        _txParser.Feed(slice);
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>
    /// Handles a complete ESP3 packet sent by the host and enqueues the appropriate simulated
    /// EnOcean firmware response unless suppressed or dropped.
    /// </summary>
    /// <param name="sender">The <see cref="Esp3ParserContext"/> raising the event.</param>
    /// <param name="packet">The complete ESP3 packet written by the host.</param>
    private void OnDeviceReceivedEsp3Packet(object? sender, Esp3Packet packet)
    {
        // Record every command observed by the simulated dongle before applying fault-injection checks.
        ReceivedCommandsOnDevice.Add(packet);
        _commandCounter++;

        // Respect fault-injection settings: non-EnOcean devices never answer ESP3, and dropped commands simulate timeouts.
        if (!Profile.IsEnOceanDevice || SuppressResponses || _commandCounter <= DropFirstNCommands)
            return;

        // Allow tests to override the automatic reply using a custom factory delegate.
        if (CustomResponseFactory is not null)
        {
            var custom = CustomResponseFactory(packet);
            if (custom is not null)
            {
                InjectRxBytes(custom);
                return;
            }
        }

        // Handle ESP3 Common Commands (PacketType == 0x05).
        if (packet.PacketType == (byte)Esp3PacketType.CommonCommand && packet.Data.Length >= 1)
        {
            var cmd = (EnOceanCommonCommand)packet.Data[0];
            switch (cmd)
            {
                case EnOceanCommonCommand.CoRdVersion:
                    InjectRxBytes(BuildVersionResponse());
                    return;

                case EnOceanCommonCommand.CoRdFrequencyInfo:
                    if (Profile.SupportsFrequencyInfo)
                    {
                        InjectRxBytes(Esp3Codec.BuildFrame(
                            Esp3PacketType.Response,
                            new byte[] { (byte)Esp3ReturnCode.Ok, Profile.FrequencyCode, Profile.ProtocolCode }));
                    }
                    else
                    {
                        InjectRxBytes(Esp3Codec.BuildFrame(
                            Esp3PacketType.Response,
                            new byte[] { (byte)Esp3ReturnCode.NotSupported }));
                    }
                    return;

                case EnOceanCommonCommand.CoRdIdBase:
                    if (Profile.SupportsIdBase)
                    {
                        var data = new byte[5];
                        data[0] = (byte)Esp3ReturnCode.Ok;
                        Buffer.BlockCopy(Profile.BaseId, 0, data, 1, 4);
                        InjectRxBytes(Esp3Codec.BuildFrame(
                            Esp3PacketType.Response,
                            data,
                            new byte[] { Profile.RemainingBaseIdWrites }));
                    }
                    else
                    {
                        InjectRxBytes(Esp3Codec.BuildFrame(
                            Esp3PacketType.Response,
                            new byte[] { (byte)Esp3ReturnCode.NotSupported }));
                    }
                    return;

                default:
                    InjectRxBytes(Esp3Codec.BuildFrame(
                        Esp3PacketType.Response,
                        new byte[] { (byte)Esp3ReturnCode.Ok }));
                    return;
            }
        }

        // C# pattern matching (`is ... or ...`) matches any outbound radio/command packet that expects an ACK response.
        if (packet.PacketType is (byte)Esp3PacketType.RadioErp1
            or (byte)Esp3PacketType.RadioErp2
            or (byte)Esp3PacketType.SmartAckCommand
            or (byte)Esp3PacketType.RemoteManCommand
            or (byte)Esp3PacketType.ConfigCommand
            or (byte)Esp3PacketType.Radio802154
            or (byte)Esp3PacketType.Command24)
        {
            InjectRxBytes(Esp3Codec.BuildFrame(
                Esp3PacketType.Response,
                new byte[] { (byte)Esp3ReturnCode.Ok }));
        }
    }

    /// <summary>Constructs the standard 33-byte ESP3 CO_RD_VERSION response frame from <see cref="Profile"/>.</summary>
    /// <returns>The framed <c>CO_RD_VERSION</c> response bytes.</returns>
    private byte[] BuildVersionResponse()
    {
        // Assemble the 33-byte CO_RD_VERSION payload: ReturnCode(1) + AppVer(4) + ApiVer(4) + ChipId(4) + ChipVer(4) + AppDesc(16).
        var data = new byte[33];
        data[0] = (byte)Esp3ReturnCode.Ok;
        Buffer.BlockCopy(Profile.AppVersion, 0, data, 1, 4);
        Buffer.BlockCopy(Profile.ApiVersion, 0, data, 5, 4);
        Buffer.BlockCopy(Profile.ChipId, 0, data, 9, 4);
        Buffer.BlockCopy(Profile.ChipVersion, 0, data, 13, 4);
        var descBytes = Encoding.ASCII.GetBytes(Profile.AppDescription);
        Buffer.BlockCopy(descBytes, 0, data, 17, Math.Min(16, descBytes.Length));
        return Esp3Codec.BuildFrame(Esp3PacketType.Response, data);
    }

    /// <summary>Closes the simulated FTDI handle if still open (<see cref="IDisposable"/> cleanup).</summary>
    public void Dispose()
    {
        // Close the fake handle if it is currently open.
        if (IsOpen)
            Close();
    }
}

