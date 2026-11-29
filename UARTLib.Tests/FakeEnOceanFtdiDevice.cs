// ============================================================================
// File: FakeEnOceanFtdiDevice.cs
// Purpose: In-memory hardware test doubles (fakes) that simulate FTDI USB-to-UART
//          chips and EnOcean/AT dongles without needing physical USB hardware.
//          Contains:
//          - FakeEnOceanProfile: Preset hardware identity/capability profiles
//          - FakeEnOceanFtdiDevice: Simulates an EnOcean ESP3 FTDI device
//          - FakeFtdiDeviceEnumerator: Simulates FTDI USB device discovery
//          - FakeFtdiBus: Virtual multi-dongle USB bus routing by serial number
//          - FakeAtFtdiDevice: Simulates a text-based AT-command serial modem
// ============================================================================

using System.Collections.Concurrent;
using System.Text;
using FTD2XX_NET;
using UARTLib;

namespace UARTLib.Tests;

/// <summary>
/// Describes the simulated firmware, FTDI chip identity, radio band, and capabilities
/// of a virtual EnOcean dongle used in unit and integration tests.
/// <para>
/// C# syntax note: <see langword="internal"/> limits visibility to this test assembly
/// (and assemblies granted <c>InternalsVisibleTo</c>), and <see langword="sealed"/>
/// prevents other classes from inheriting from it.
/// </para>
/// </summary>
internal sealed class FakeEnOceanProfile
{
    // `{ get; init; }` means the property can be set when creating the object (`new() { ... }`),
    // but becomes read-only afterward so tests cannot accidentally mutate shared profile settings.

    /// <summary>Simulated FTDI USB serial number (e.g. "FTUSB300").</summary>
    public string SerialNumber { get; init; } = "FT300001";
    /// <summary>Simulated USB product description reported by the FTDI driver.</summary>
    public string FtdiDescription { get; init; } = "EnOcean USB 300 DB";
    /// <summary>Simulated FTDI silicon chip model (e.g. FT232R or X-Series).</summary>
    public FTDI.FT_DEVICE DeviceType { get; init; } = FTDI.FT_DEVICE.FT_DEVICE_232R;
    /// <summary>4-byte firmware application version returned by CO_RD_VERSION.</summary>
    public byte[] AppVersion { get; init; } = { 2, 15, 0, 0 };
    /// <summary>4-byte ESP3 API version returned by CO_RD_VERSION.</summary>
    public byte[] ApiVersion { get; init; } = { 2, 6, 3, 0 };
    /// <summary>4-byte unique EnOcean chip ID (EURID).</summary>
    public byte[] ChipId { get; init; } = { 0x05, 0x12, 0x34, 0x56 };
    /// <summary>4-byte hardware chip version bytes.</summary>
    public byte[] ChipVersion { get; init; } = { 0x45, 0x4F, 0x01, 0x03 };
    /// <summary>ASCII application name returned in bytes 17..32 of CO_RD_VERSION.</summary>
    public string AppDescription { get; init; } = "GATEWAYCTRL";
    /// <summary>Whether this simulated firmware supports CO_RD_FREQUENCY_INFO (0x25).</summary>
    public bool SupportsFrequencyInfo { get; init; } = true;
    /// <summary>Frequency code returned in CO_RD_FREQUENCY_INFO (0x01 = 868.3 MHz).</summary>
    public byte FrequencyCode { get; init; } = 0x01; // 868.3 MHz
    /// <summary>Air protocol code returned in CO_RD_FREQUENCY_INFO (0x00 = ERP1, 0x01 = ERP2).</summary>
    public byte ProtocolCode { get; init; } = 0x00;  // ERP1
    /// <summary>Whether this simulated firmware supports CO_RD_IDBASE.</summary>
    public bool SupportsIdBase { get; init; } = true;
    /// <summary>4-byte Base ID returned by CO_RD_IDBASE.</summary>
    public byte[] BaseId { get; init; } = { 0xFF, 0xAA, 0xBB, 0x00 };
    /// <summary>Remaining Base ID write cycles returned in CO_RD_IDBASE optional data.</summary>
    public byte RemainingBaseIdWrites { get; init; } = 10;
    /// <summary>If <see langword="false"/>, the fake device behaves like a non-EnOcean FTDI serial adapter and ignores ESP3 probes.</summary>
    public bool IsEnOceanDevice { get; init; } = true;

    // The `static` factory methods below use C# expression-bodied syntax (`=> new() { ... }`),
    // where `new()` infers the return type `FakeEnOceanProfile`.

    /// <summary>Creates a simulated classic EnOcean USB 300 (868.3 MHz ERP1, no CO_RD_FREQUENCY_INFO support).</summary>
    /// <param name="serial">Optional FTDI serial number override.</param>
    public static FakeEnOceanProfile Usb300(string serial = "FTUSB300") => new()
    {
        SerialNumber = serial,
        FtdiDescription = "EnOcean USB 300",
        DeviceType = FTDI.FT_DEVICE.FT_DEVICE_232R,
        AppDescription = "GATEWAYCTRL",
        SupportsFrequencyInfo = false, // Classic USB 300 / TCM 310 returns RET_NOT_SUPPORTED to 0x25
        ChipId = new byte[] { 0x01, 0xA0, 0xB1, 0xC2 },
        BaseId = new byte[] { 0xFF, 0x80, 0x00, 0x00 }
    };

    /// <summary>Creates a simulated EnOcean USB 300U (902.875 MHz North America, ERP1).</summary>
    /// <param name="serial">Optional FTDI serial number override.</param>
    public static FakeEnOceanProfile Usb300U(string serial = "FTUSB300U") => new()
    {
        SerialNumber = serial,
        FtdiDescription = "EnOcean USB 300U",
        DeviceType = FTDI.FT_DEVICE.FT_DEVICE_232R,
        AppDescription = "GATEWAYCTRL",
        SupportsFrequencyInfo = true,
        FrequencyCode = 0x02, // 902.875 MHz
        ProtocolCode = 0x00   // ERP1
    };

    /// <summary>Creates a simulated EnOcean USB 300C (315 MHz, ERP1).</summary>
    /// <param name="serial">Optional FTDI serial number override.</param>
    public static FakeEnOceanProfile Usb300C(string serial = "FTUSB300C") => new()
    {
        SerialNumber = serial,
        FtdiDescription = "EnOcean USB 300C",
        DeviceType = FTDI.FT_DEVICE.FT_DEVICE_232R,
        AppDescription = "GATEWAYCTRL",
        SupportsFrequencyInfo = true,
        FrequencyCode = 0x00, // 315 MHz
        ProtocolCode = 0x00   // ERP1
    };

    /// <summary>Creates a simulated EnOcean USB 300DB (868.3 MHz ERP1 on FTDI X-Series chip).</summary>
    /// <param name="serial">Optional FTDI serial number override.</param>
    public static FakeEnOceanProfile Usb300Db(string serial = "FTUSB300DB") => new()
    {
        SerialNumber = serial,
        FtdiDescription = "USB 300DB",
        DeviceType = FTDI.FT_DEVICE.FT_DEVICE_X_SERIES,
        AppDescription = "GATEWAYCTRL",
        SupportsFrequencyInfo = true,
        FrequencyCode = 0x01,
        ProtocolCode = 0x00
    };

    /// <summary>Creates a simulated EnOcean USB 310 / TCM 310 (868.3 MHz ERP1).</summary>
    /// <param name="serial">Optional FTDI serial number override.</param>
    public static FakeEnOceanProfile Usb310(string serial = "FTUSB310") => new()
    {
        SerialNumber = serial,
        FtdiDescription = "EnOcean USB 310",
        DeviceType = FTDI.FT_DEVICE.FT_DEVICE_X_SERIES,
        AppDescription = "TCM310",
        SupportsFrequencyInfo = false
    };

    /// <summary>Creates a simulated EnOcean USB 400J (928 MHz Japan, ERP2).</summary>
    /// <param name="serial">Optional FTDI serial number override.</param>
    public static FakeEnOceanProfile Usb400J(string serial = "FTUSB400J") => new()
    {
        SerialNumber = serial,
        FtdiDescription = "EnOcean USB 400J",
        DeviceType = FTDI.FT_DEVICE.FT_DEVICE_X_SERIES,
        AppDescription = "GATEWAYCTRL",
        SupportsFrequencyInfo = true,
        FrequencyCode = 0x04, // 928 MHz
        ProtocolCode = 0x01   // ERP2
    };

    /// <summary>Creates a simulated EnOcean USB 500U (902.875 MHz North America, ERP2).</summary>
    /// <param name="serial">Optional FTDI serial number override.</param>
    public static FakeEnOceanProfile Usb500U(string serial = "FTUSB500U") => new()
    {
        SerialNumber = serial,
        FtdiDescription = "EnOcean USB 500U",
        DeviceType = FTDI.FT_DEVICE.FT_DEVICE_X_SERIES,
        AppDescription = "TCM515",
        SupportsFrequencyInfo = true,
        FrequencyCode = 0x02, // 902.875 MHz
        ProtocolCode = 0x01   // ERP2
    };

    /// <summary>Creates a simulated EnOcean USB 515 (868.3 MHz, ERP2).</summary>
    /// <param name="serial">Optional FTDI serial number override.</param>
    public static FakeEnOceanProfile Usb515(string serial = "FTUSB515") => new()
    {
        SerialNumber = serial,
        FtdiDescription = "EnOcean USB 515",
        DeviceType = FTDI.FT_DEVICE.FT_DEVICE_X_SERIES,
        AppDescription = "TCM515",
        SupportsFrequencyInfo = true,
        FrequencyCode = 0x01, // 868.3 MHz
        ProtocolCode = 0x01   // ERP2
    };

    /// <summary>Creates a simulated EnOcean EOP 350 programmer board (FT2232H, 868.3 MHz ERP1).</summary>
    /// <param name="serial">Optional FTDI serial number override.</param>
    public static FakeEnOceanProfile Eop350(string serial = "FTEOP350A") => new()
    {
        SerialNumber = serial,
        FtdiDescription = "EnOcean EOP 350",
        DeviceType = FTDI.FT_DEVICE.FT_DEVICE_2232H,
        AppDescription = "GATEWAYCTRL",
        SupportsFrequencyInfo = true,
        FrequencyCode = 0x01,
        ProtocolCode = 0x00
    };

    /// <summary>Creates a simulated generic non-EnOcean FTDI serial adapter that does not answer ESP3 probes.</summary>
    /// <param name="serial">Optional FTDI serial number override.</param>
    public static FakeEnOceanProfile NonEnOcean(string serial = "FTOTHER01") => new()
    {
        SerialNumber = serial,
        FtdiDescription = "Generic Serial Adapter",
        DeviceType = FTDI.FT_DEVICE.FT_DEVICE_232R,
        IsEnOceanDevice = false
    };
}

/// <summary>
/// In-memory fake implementation of <see cref="IFtdiDevice"/> that mimics an EnOcean USB
/// dongle's FTDI chip and ESP3 firmware without real USB hardware.
/// <para>
/// Bytes written by the driver via <see cref="Write"/> are parsed by an internal
/// <see cref="Esp3ParserContext"/>; valid commands automatically enqueue realistic ESP3
/// responses into the RX buffer for <see cref="Read"/> to consume.
/// </para>
/// </summary>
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
    /// <summary>Optional callback (`Func&lt;Esp3Packet, byte[]?&gt;?`) allowing tests to return custom raw response bytes.</summary>
    public Func<Esp3Packet, byte[]?>? CustomResponseFactory { get; set; }

    private int _commandCounter;

    /// <summary>
    /// Creates a new fake EnOcean FTDI device using the supplied profile, or <see cref="FakeEnOceanProfile.Usb515"/>
    /// if <paramref name="profile"/> is null (`??` is the null-coalescing operator).
    /// </summary>
    /// <param name="profile">Optional simulated dongle profile.</param>
    public FakeEnOceanFtdiDevice(FakeEnOceanProfile? profile = null)
    {
        Profile = profile ?? FakeEnOceanProfile.Usb515();
        _txParser.PacketReceived += OnDeviceReceivedEsp3Packet;
    }

    /// <summary>Enqueues raw bytes into the simulated RX buffer as if received over UART from the dongle.</summary>
    /// <param name="bytes">Raw wire bytes to enqueue.</param>
    public void InjectRxBytes(byte[] bytes)
    {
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
    public FTDI.FT_STATUS OpenBySerialNumber(string serialNumber)
    {
        if (OpenStatus != FTDI.FT_STATUS.FT_OK)
            return OpenStatus;

        if (!string.Equals(serialNumber, Profile.SerialNumber, StringComparison.OrdinalIgnoreCase))
            return FTDI.FT_STATUS.FT_DEVICE_NOT_FOUND;

        IsOpen = true;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Simulates opening the FTDI device by OS enumeration index.</summary>
    public FTDI.FT_STATUS OpenByIndex(uint index)
    {
        if (OpenStatus != FTDI.FT_STATUS.FT_OK)
            return OpenStatus;

        IsOpen = true;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Simulates opening the FTDI device by USB hub location ID.</summary>
    public FTDI.FT_STATUS OpenByLocation(uint location)
    {
        if (OpenStatus != FTDI.FT_STATUS.FT_OK)
            return OpenStatus;

        IsOpen = true;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Marks the device closed and increments <see cref="CloseCount"/>.</summary>
    public FTDI.FT_STATUS Close()
    {
        IsOpen = false;
        CloseCount++;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Records a device reset call.</summary>
    public FTDI.FT_STATUS ResetDevice()
    {
        ResetCount++;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Records a buffer purge and clears queued RX bytes if <c>FT_PURGE_RX</c> bit is set.</summary>
    public FTDI.FT_STATUS Purge(uint mask)
    {
        PurgeCount++;
        if ((mask & FTDI.FT_PURGE.FT_PURGE_RX) != 0)
        {
            lock (_rxLock)
                _rxBuffer.Clear();
        }
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Records the requested baud rate unless <see cref="SetBaudRateStatus"/> injects an error.</summary>
    public FTDI.FT_STATUS SetBaudRate(uint baudRate)
    {
        if (SetBaudRateStatus != FTDI.FT_STATUS.FT_OK)
            return SetBaudRateStatus;
        ConfiguredBaudRate = baudRate;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Records 8N1/data framing parameters unless <see cref="SetDataCharacteristicsStatus"/> injects an error.</summary>
    public FTDI.FT_STATUS SetDataCharacteristics(byte dataBits, byte stopBits, byte parity)
    {
        if (SetDataCharacteristicsStatus != FTDI.FT_STATUS.FT_OK)
            return SetDataCharacteristicsStatus;
        ConfiguredDataBits = dataBits;
        ConfiguredStopBits = stopBits;
        ConfiguredParity = parity;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Records UART flow-control mode unless <see cref="SetFlowControlStatus"/> injects an error.</summary>
    public FTDI.FT_STATUS SetFlowControl(ushort flowControl, byte xon, byte xoff)
    {
        if (SetFlowControlStatus != FTDI.FT_STATUS.FT_OK)
            return SetFlowControlStatus;
        ConfiguredFlowControl = flowControl;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Records read and write timeouts configured by the driver.</summary>
    public FTDI.FT_STATUS SetTimeouts(uint readTimeout, uint writeTimeout)
    {
        ConfiguredReadTimeout = readTimeout;
        ConfiguredWriteTimeout = writeTimeout;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Records the FTDI USB latency timer in milliseconds.</summary>
    public FTDI.FT_STATUS SetLatency(byte latency)
    {
        ConfiguredLatency = latency;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Returns the simulated FTDI serial number via an <see langword="out"/> parameter.</summary>
    public FTDI.FT_STATUS GetSerialNumber(out string serialNumber)
    {
        serialNumber = Profile.SerialNumber;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Returns the simulated FTDI USB description via an <see langword="out"/> parameter.</summary>
    public FTDI.FT_STATUS GetDescription(out string description)
    {
        description = Profile.FtdiDescription;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Returns the simulated FTDI chip type via a <see langword="ref"/> parameter.</summary>
    public FTDI.FT_STATUS GetDeviceType(ref FTDI.FT_DEVICE deviceType)
    {
        deviceType = Profile.DeviceType;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Reports how many unread bytes are currently waiting in the simulated RX queue.</summary>
    public FTDI.FT_STATUS GetRxBytesAvailable(ref uint rxQueue)
    {
        if (NextGetRxStatus != FTDI.FT_STATUS.FT_OK)
            return NextGetRxStatus;

        lock (_rxLock)
            rxQueue = (uint)_rxBuffer.Count;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Reports zero pending TX bytes (writes complete immediately in the fake).</summary>
    public FTDI.FT_STATUS GetTxBytesWaiting(ref uint txQueue)
    {
        txQueue = 0;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Reads up to <paramref name="numBytesToRead"/> (capped by <see cref="MaxBytesPerRead"/>) from the RX queue.</summary>
    public FTDI.FT_STATUS Read(byte[] dataBuffer, uint numBytesToRead, ref uint numBytesRead)
    {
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
    public FTDI.FT_STATUS Write(byte[] dataBuffer, int numBytesToWrite, ref uint numBytesWritten)
    {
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
    private void OnDeviceReceivedEsp3Packet(object? sender, Esp3Packet packet)
    {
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
    private byte[] BuildVersionResponse()
    {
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
        if (IsOpen)
            Close();
    }
}

/// <summary>
/// In-memory fake implementation of <see cref="IFtdiDeviceEnumerator"/> returning a
/// test-controlled list of <see cref="FtdiDeviceInfo"/> descriptors and counting rescans.
/// </summary>
internal sealed class FakeFtdiDeviceEnumerator : IFtdiDeviceEnumerator
{
    /// <summary>Mutable list of simulated FTDI devices currently "plugged in".</summary>
    public List<FtdiDeviceInfo> Devices { get; } = new();
    /// <summary>Number of times <see cref="Rescan"/> has been invoked.</summary>
    public int RescanCount { get; private set; }

    /// <summary>Simulates asking the FTDI driver to rescan the USB bus.</summary>
    public FTDI.FT_STATUS Rescan()
    {
        RescanCount++;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Returns a snapshot copy (<c>.ToList()</c>) of the simulated connected devices.</summary>
    public IReadOnlyList<FtdiDeviceInfo> GetDeviceList() => Devices.ToList();
}

/// <summary>
/// Virtual multi-dongle USB bus that pairs a <see cref="FakeFtdiDeviceEnumerator"/> with
/// per-serial <see cref="FakeEnOceanFtdiDevice"/> instances, routing each <see cref="IFtdiDevice"/>
/// handle to the correct virtual dongle when opened by serial number or index.
/// </summary>
internal sealed class FakeFtdiBus
{
    // ConcurrentDictionary allows multiple dongles/threads to look up devices simultaneously without locks.
    private readonly ConcurrentDictionary<string, FakeEnOceanFtdiDevice> _devicesBySerial = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Enumerator exposed to <see cref="FtdiUartManager"/> and <see cref="DeviceMonitorService"/>.</summary>
    public FakeFtdiDeviceEnumerator Enumerator { get; } = new();

    /// <summary>
    /// Creates a <see cref="FakeEnOceanFtdiDevice"/> for <paramref name="profile"/>, adds it to
    /// the bus lookup table and enumerator device list, and returns it so tests can inject RX packets or errors.
    /// </summary>
    public FakeEnOceanFtdiDevice Register(FakeEnOceanProfile profile)
    {
        var dev = new FakeEnOceanFtdiDevice(profile);
        _devicesBySerial[profile.SerialNumber] = dev;
        Enumerator.Devices.Add(new FtdiDeviceInfo(
            profile.SerialNumber,
            profile.FtdiDescription,
            profile.DeviceType,
            0x04036001,
            (uint)Enumerator.Devices.Count,
            0));
        return dev;
    }

    /// <summary>Factory method creating a fresh routing wrapper for <see cref="FtdiUartManager"/>.</summary>
    public IFtdiDevice CreateRouter() => new RoutingFakeFtdiDevice(_devicesBySerial);

    /// <summary>
    /// Thin <see cref="IFtdiDevice"/> proxy that binds to a specific <see cref="FakeEnOceanFtdiDevice"/>
    /// once <see cref="OpenBySerialNumber"/> or <see cref="OpenByIndex"/> is called.
    /// </summary>
    private sealed class RoutingFakeFtdiDevice : IFtdiDevice
    {
        private readonly ConcurrentDictionary<string, FakeEnOceanFtdiDevice> _devices;
        private FakeEnOceanFtdiDevice? _target;

        /// <summary>Initializes the router with the bus's serial-to-device dictionary.</summary>
        public RoutingFakeFtdiDevice(ConcurrentDictionary<string, FakeEnOceanFtdiDevice> devices)
        {
            _devices = devices;
        }

        /// <summary>Gets whether the bound target device is open (`?.` is null-conditional; `??` falls back to false).</summary>
        public bool IsOpen => _target?.IsOpen ?? false;

        /// <summary>Looks up the target fake dongle by serial number and delegates opening to it.</summary>
        public FTDI.FT_STATUS OpenBySerialNumber(string serialNumber)
        {
            if (!_devices.TryGetValue(serialNumber, out var dev))
                return FTDI.FT_STATUS.FT_DEVICE_NOT_FOUND;
            _target = dev;
            return dev.OpenBySerialNumber(serialNumber);
        }

        /// <summary>Binds to the Nth device in the bus dictionary and delegates opening to it.</summary>
        public FTDI.FT_STATUS OpenByIndex(uint index)
        {
            var list = _devices.Values.ToList();
            if (index >= list.Count) return FTDI.FT_STATUS.FT_DEVICE_NOT_FOUND;
            _target = list[(int)index];
            return _target.OpenByIndex(index);
        }

        public FTDI.FT_STATUS OpenByLocation(uint location) => OpenByIndex(location);
        public FTDI.FT_STATUS Close() => _target?.Close() ?? FTDI.FT_STATUS.FT_OK;
        public FTDI.FT_STATUS ResetDevice() => _target?.ResetDevice() ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS Purge(uint mask) => _target?.Purge(mask) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS SetBaudRate(uint baudRate) => _target?.SetBaudRate(baudRate) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS SetDataCharacteristics(byte dataBits, byte stopBits, byte parity) => _target?.SetDataCharacteristics(dataBits, stopBits, parity) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS SetFlowControl(ushort flowControl, byte xon, byte xoff) => _target?.SetFlowControl(flowControl, xon, xoff) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS SetTimeouts(uint readTimeout, uint writeTimeout) => _target?.SetTimeouts(readTimeout, writeTimeout) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS SetLatency(byte latency) => _target?.SetLatency(latency) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS GetSerialNumber(out string serialNumber)
        {
            if (_target is null) { serialNumber = string.Empty; return FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED; }
            return _target.GetSerialNumber(out serialNumber);
        }
        public FTDI.FT_STATUS GetDescription(out string description)
        {
            if (_target is null) { description = string.Empty; return FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED; }
            return _target.GetDescription(out description);
        }
        public FTDI.FT_STATUS GetDeviceType(ref FTDI.FT_DEVICE deviceType)
        {
            if (_target is null) return FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
            return _target.GetDeviceType(ref deviceType);
        }
        public FTDI.FT_STATUS GetRxBytesAvailable(ref uint rxQueue) => _target?.GetRxBytesAvailable(ref rxQueue) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS GetTxBytesWaiting(ref uint txQueue) => _target?.GetTxBytesWaiting(ref txQueue) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS Read(byte[] dataBuffer, uint numBytesToRead, ref uint numBytesRead) => _target?.Read(dataBuffer, numBytesToRead, ref numBytesRead) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS Write(byte[] dataBuffer, int numBytesToWrite, ref uint numBytesWritten) => _target?.Write(dataBuffer, numBytesToWrite, ref numBytesWritten) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public void Dispose() => _target?.Dispose();
    }
}

/// <summary>
/// In-memory fake <see cref="IFtdiDevice"/> simulating a text-based AT-command serial device
/// (responding to <c>AT</c>, <c>ATI</c>, <c>AT+VER</c>, and <c>AT+RESET</c> terminated by CRLF).
/// Used to test the <c>generic-at-uart</c> JSON protocol profile and protocol hot-swapping.
/// </summary>
internal sealed class FakeAtFtdiDevice : IFtdiDevice
{
    private readonly object _lock = new();
    private readonly Queue<byte> _rx = new();
    private readonly StringBuilder _txLine = new();
    private readonly string _serial;
    private readonly string _infoText;
    private readonly string _versionText;

    /// <summary>Whether this fake AT device is open.</summary>
    public bool IsOpen { get; private set; }
    /// <summary>Last baud rate configured on this fake AT device.</summary>
    public uint ConfiguredBaudRate { get; private set; }

    /// <summary>Initializes the fake AT device with its serial number, ATI info text, and AT+VER response.</summary>
    public FakeAtFtdiDevice(string serial, string infoText, string versionText)
    {
        _serial = serial;
        _infoText = infoText;
        _versionText = versionText;
    }

    /// <summary>Simulates opening by matching serial number case-insensitively.</summary>
    public FTDI.FT_STATUS OpenBySerialNumber(string serialNumber)
    {
        if (!string.Equals(serialNumber, _serial, StringComparison.OrdinalIgnoreCase))
            return FTDI.FT_STATUS.FT_DEVICE_NOT_FOUND;
        IsOpen = true;
        return FTDI.FT_STATUS.FT_OK;
    }

    public FTDI.FT_STATUS OpenByIndex(uint index) { IsOpen = true; return FTDI.FT_STATUS.FT_OK; }
    public FTDI.FT_STATUS OpenByLocation(uint location) { IsOpen = true; return FTDI.FT_STATUS.FT_OK; }
    public FTDI.FT_STATUS Close() { IsOpen = false; return FTDI.FT_STATUS.FT_OK; }
    public FTDI.FT_STATUS ResetDevice() => FTDI.FT_STATUS.FT_OK;
    public FTDI.FT_STATUS Purge(uint mask)
    {
        if ((mask & FTDI.FT_PURGE.FT_PURGE_RX) != 0)
        {
            lock (_lock) _rx.Clear();
        }
        return FTDI.FT_STATUS.FT_OK;
    }
    public FTDI.FT_STATUS SetBaudRate(uint baudRate) { ConfiguredBaudRate = baudRate; return FTDI.FT_STATUS.FT_OK; }
    public FTDI.FT_STATUS SetDataCharacteristics(byte dataBits, byte stopBits, byte parity) => FTDI.FT_STATUS.FT_OK;
    public FTDI.FT_STATUS SetFlowControl(ushort flowControl, byte xon, byte xoff) => FTDI.FT_STATUS.FT_OK;
    public FTDI.FT_STATUS SetTimeouts(uint readTimeout, uint writeTimeout) => FTDI.FT_STATUS.FT_OK;
    public FTDI.FT_STATUS SetLatency(byte latency) => FTDI.FT_STATUS.FT_OK;
    public FTDI.FT_STATUS GetSerialNumber(out string serialNumber) { serialNumber = _serial; return FTDI.FT_STATUS.FT_OK; }
    public FTDI.FT_STATUS GetDescription(out string description) { description = "FTDI AT Serial Adapter"; return FTDI.FT_STATUS.FT_OK; }
    public FTDI.FT_STATUS GetDeviceType(ref FTDI.FT_DEVICE deviceType) { deviceType = FTDI.FT_DEVICE.FT_DEVICE_232R; return FTDI.FT_STATUS.FT_OK; }

    /// <summary>Reports how many UTF-8 response bytes are waiting in the RX queue.</summary>
    public FTDI.FT_STATUS GetRxBytesAvailable(ref uint rxQueue)
    {
        lock (_lock) rxQueue = (uint)_rx.Count;
        return FTDI.FT_STATUS.FT_OK;
    }

    public FTDI.FT_STATUS GetTxBytesWaiting(ref uint txQueue) { txQueue = 0; return FTDI.FT_STATUS.FT_OK; }

    /// <summary>Reads buffered UTF-8 AT response bytes into <paramref name="dataBuffer"/>.</summary>
    public FTDI.FT_STATUS Read(byte[] dataBuffer, uint numBytesToRead, ref uint numBytesRead)
    {
        lock (_lock)
        {
            int count = (int)Math.Min(numBytesToRead, (uint)_rx.Count);
            for (int i = 0; i < count; i++)
                dataBuffer[i] = _rx.Dequeue();
            numBytesRead = (uint)count;
        }
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>
    /// Buffers incoming UTF-8 bytes, splits on <c>\r\n</c> line delimiters (`current[..idx]` is C#
    /// range slice syntax), and dispatches each complete AT command line.
    /// </summary>
    public FTDI.FT_STATUS Write(byte[] dataBuffer, int numBytesToWrite, ref uint numBytesWritten)
    {
        string chunk = Encoding.UTF8.GetString(dataBuffer, 0, numBytesToWrite);
        numBytesWritten = (uint)numBytesToWrite;
        _txLine.Append(chunk);

        string current = _txLine.ToString();
        int idx;
        while ((idx = current.IndexOf("\r\n", StringComparison.Ordinal)) >= 0)
        {
            string cmd = current[..idx].Trim();
            current = current[(idx + 2)..];
            HandleAtCommand(cmd);
        }
        _txLine.Clear();
        _txLine.Append(current);
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Generates the simulated AT reply line using a C# <see langword="switch"/> expression.</summary>
    private void HandleAtCommand(string cmd)
    {
        string response = cmd.ToUpperInvariant() switch
        {
            "AT" => "OK\r\n",
            "ATI" => $"{_infoText}\r\n",
            "AT+VER" => $"{_versionText}\r\n",
            "AT+RESET" => "OK\r\n",
            _ => "ERROR\r\n"
        };
        byte[] bytes = Encoding.UTF8.GetBytes(response);
        lock (_lock)
        {
            foreach (byte b in bytes)
                _rx.Enqueue(b);
        }
    }

    /// <summary>Closes the simulated AT device handle.</summary>
    public void Dispose() => Close();
}

