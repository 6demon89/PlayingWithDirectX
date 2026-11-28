using System.Collections.Concurrent;
using System.Text;
using FTD2XX_NET;
using UARTLib;

namespace UARTLib.Tests;

internal sealed class FakeEnOceanProfile
{
    public string SerialNumber { get; init; } = "FT300001";
    public string FtdiDescription { get; init; } = "EnOcean USB 300 DB";
    public FTDI.FT_DEVICE DeviceType { get; init; } = FTDI.FT_DEVICE.FT_DEVICE_232R;
    public byte[] AppVersion { get; init; } = { 2, 15, 0, 0 };
    public byte[] ApiVersion { get; init; } = { 2, 6, 3, 0 };
    public byte[] ChipId { get; init; } = { 0x05, 0x12, 0x34, 0x56 };
    public byte[] ChipVersion { get; init; } = { 0x45, 0x4F, 0x01, 0x03 };
    public string AppDescription { get; init; } = "GATEWAYCTRL";
    public bool SupportsFrequencyInfo { get; init; } = true;
    public byte FrequencyCode { get; init; } = 0x01; // 868.3 MHz
    public byte ProtocolCode { get; init; } = 0x00;  // ERP1
    public bool SupportsIdBase { get; init; } = true;
    public byte[] BaseId { get; init; } = { 0xFF, 0xAA, 0xBB, 0x00 };
    public byte RemainingBaseIdWrites { get; init; } = 10;
    public bool IsEnOceanDevice { get; init; } = true;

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

    public static FakeEnOceanProfile Usb310(string serial = "FTUSB310") => new()
    {
        SerialNumber = serial,
        FtdiDescription = "EnOcean USB 310",
        DeviceType = FTDI.FT_DEVICE.FT_DEVICE_X_SERIES,
        AppDescription = "TCM310",
        SupportsFrequencyInfo = false
    };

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

    public static FakeEnOceanProfile NonEnOcean(string serial = "FTOTHER01") => new()
    {
        SerialNumber = serial,
        FtdiDescription = "Generic Serial Adapter",
        DeviceType = FTDI.FT_DEVICE.FT_DEVICE_232R,
        IsEnOceanDevice = false
    };
}

internal sealed class FakeEnOceanFtdiDevice : IFtdiDevice
{
    private readonly object _rxLock = new();
    private readonly Queue<byte> _rxBuffer = new();
    private readonly Esp3ParserContext _txParser = new();

    public FakeEnOceanProfile Profile { get; }
    public List<byte[]> TransmittedWrites { get; } = new();
    public List<Esp3Packet> ReceivedCommandsOnDevice { get; } = new();

    public bool IsOpen { get; private set; }
    public int CloseCount { get; private set; }
    public int ResetCount { get; private set; }
    public int PurgeCount { get; private set; }
    public uint ConfiguredBaudRate { get; private set; }
    public byte ConfiguredDataBits { get; private set; }
    public byte ConfiguredStopBits { get; private set; }
    public byte ConfiguredParity { get; private set; }
    public ushort ConfiguredFlowControl { get; private set; }
    public byte ConfiguredLatency { get; private set; }
    public uint ConfiguredReadTimeout { get; private set; }
    public uint ConfiguredWriteTimeout { get; private set; }

    public FTDI.FT_STATUS OpenStatus { get; set; } = FTDI.FT_STATUS.FT_OK;
    public FTDI.FT_STATUS SetBaudRateStatus { get; set; } = FTDI.FT_STATUS.FT_OK;
    public FTDI.FT_STATUS SetDataCharacteristicsStatus { get; set; } = FTDI.FT_STATUS.FT_OK;
    public FTDI.FT_STATUS SetFlowControlStatus { get; set; } = FTDI.FT_STATUS.FT_OK;
    public FTDI.FT_STATUS NextGetRxStatus { get; set; } = FTDI.FT_STATUS.FT_OK;
    public FTDI.FT_STATUS NextReadStatus { get; set; } = FTDI.FT_STATUS.FT_OK;
    public FTDI.FT_STATUS NextWriteStatus { get; set; } = FTDI.FT_STATUS.FT_OK;
    public bool SimulateZeroBytesWritten { get; set; }
    public int MaxBytesPerWrite { get; set; } = int.MaxValue;
    public int MaxBytesPerRead { get; set; } = int.MaxValue;
    public int DropFirstNCommands { get; set; }
    public bool SuppressResponses { get; set; }
    public Func<Esp3Packet, byte[]?>? CustomResponseFactory { get; set; }

    private int _commandCounter;

    public FakeEnOceanFtdiDevice(FakeEnOceanProfile? profile = null)
    {
        Profile = profile ?? FakeEnOceanProfile.Usb515();
        _txParser.PacketReceived += OnDeviceReceivedEsp3Packet;
    }

    public void InjectRxBytes(byte[] bytes)
    {
        lock (_rxLock)
        {
            foreach (var b in bytes)
                _rxBuffer.Enqueue(b);
        }
    }

    public void InjectRxPacket(Esp3Packet packet) => InjectRxBytes(packet.ToBytes());

    public FTDI.FT_STATUS OpenBySerialNumber(string serialNumber)
    {
        if (OpenStatus != FTDI.FT_STATUS.FT_OK)
            return OpenStatus;

        if (!string.Equals(serialNumber, Profile.SerialNumber, StringComparison.OrdinalIgnoreCase))
            return FTDI.FT_STATUS.FT_DEVICE_NOT_FOUND;

        IsOpen = true;
        return FTDI.FT_STATUS.FT_OK;
    }

    public FTDI.FT_STATUS OpenByIndex(uint index)
    {
        if (OpenStatus != FTDI.FT_STATUS.FT_OK)
            return OpenStatus;

        IsOpen = true;
        return FTDI.FT_STATUS.FT_OK;
    }

    public FTDI.FT_STATUS OpenByLocation(uint location)
    {
        if (OpenStatus != FTDI.FT_STATUS.FT_OK)
            return OpenStatus;

        IsOpen = true;
        return FTDI.FT_STATUS.FT_OK;
    }

    public FTDI.FT_STATUS Close()
    {
        IsOpen = false;
        CloseCount++;
        return FTDI.FT_STATUS.FT_OK;
    }

    public FTDI.FT_STATUS ResetDevice()
    {
        ResetCount++;
        return FTDI.FT_STATUS.FT_OK;
    }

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

    public FTDI.FT_STATUS SetBaudRate(uint baudRate)
    {
        if (SetBaudRateStatus != FTDI.FT_STATUS.FT_OK)
            return SetBaudRateStatus;
        ConfiguredBaudRate = baudRate;
        return FTDI.FT_STATUS.FT_OK;
    }

    public FTDI.FT_STATUS SetDataCharacteristics(byte dataBits, byte stopBits, byte parity)
    {
        if (SetDataCharacteristicsStatus != FTDI.FT_STATUS.FT_OK)
            return SetDataCharacteristicsStatus;
        ConfiguredDataBits = dataBits;
        ConfiguredStopBits = stopBits;
        ConfiguredParity = parity;
        return FTDI.FT_STATUS.FT_OK;
    }

    public FTDI.FT_STATUS SetFlowControl(ushort flowControl, byte xon, byte xoff)
    {
        if (SetFlowControlStatus != FTDI.FT_STATUS.FT_OK)
            return SetFlowControlStatus;
        ConfiguredFlowControl = flowControl;
        return FTDI.FT_STATUS.FT_OK;
    }

    public FTDI.FT_STATUS SetTimeouts(uint readTimeout, uint writeTimeout)
    {
        ConfiguredReadTimeout = readTimeout;
        ConfiguredWriteTimeout = writeTimeout;
        return FTDI.FT_STATUS.FT_OK;
    }

    public FTDI.FT_STATUS SetLatency(byte latency)
    {
        ConfiguredLatency = latency;
        return FTDI.FT_STATUS.FT_OK;
    }

    public FTDI.FT_STATUS GetSerialNumber(out string serialNumber)
    {
        serialNumber = Profile.SerialNumber;
        return FTDI.FT_STATUS.FT_OK;
    }

    public FTDI.FT_STATUS GetDescription(out string description)
    {
        description = Profile.FtdiDescription;
        return FTDI.FT_STATUS.FT_OK;
    }

    public FTDI.FT_STATUS GetDeviceType(ref FTDI.FT_DEVICE deviceType)
    {
        deviceType = Profile.DeviceType;
        return FTDI.FT_STATUS.FT_OK;
    }

    public FTDI.FT_STATUS GetRxBytesAvailable(ref uint rxQueue)
    {
        if (NextGetRxStatus != FTDI.FT_STATUS.FT_OK)
            return NextGetRxStatus;

        lock (_rxLock)
            rxQueue = (uint)_rxBuffer.Count;
        return FTDI.FT_STATUS.FT_OK;
    }

    public FTDI.FT_STATUS GetTxBytesWaiting(ref uint txQueue)
    {
        txQueue = 0;
        return FTDI.FT_STATUS.FT_OK;
    }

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

    public FTDI.FT_STATUS Write(byte[] dataBuffer, int numBytesToWrite, ref uint numBytesWritten)
    {
        if (NextWriteStatus != FTDI.FT_STATUS.FT_OK)
            return NextWriteStatus;

        if (SimulateZeroBytesWritten)
        {
            numBytesWritten = 0;
            return FTDI.FT_STATUS.FT_OK;
        }

        int count = Math.Min(numBytesToWrite, MaxBytesPerWrite);
        var slice = new byte[count];
        Buffer.BlockCopy(dataBuffer, 0, slice, 0, count);
        TransmittedWrites.Add(slice);
        numBytesWritten = (uint)count;

        _txParser.Feed(slice);
        return FTDI.FT_STATUS.FT_OK;
    }

    private void OnDeviceReceivedEsp3Packet(object? sender, Esp3Packet packet)
    {
        ReceivedCommandsOnDevice.Add(packet);
        _commandCounter++;

        if (!Profile.IsEnOceanDevice || SuppressResponses || _commandCounter <= DropFirstNCommands)
            return;

        if (CustomResponseFactory is not null)
        {
            var custom = CustomResponseFactory(packet);
            if (custom is not null)
            {
                InjectRxBytes(custom);
                return;
            }
        }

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

    public void Dispose()
    {
        if (IsOpen)
            Close();
    }
}

internal sealed class FakeFtdiDeviceEnumerator : IFtdiDeviceEnumerator
{
    public List<FtdiDeviceInfo> Devices { get; } = new();
    public int RescanCount { get; private set; }

    public FTDI.FT_STATUS Rescan()
    {
        RescanCount++;
        return FTDI.FT_STATUS.FT_OK;
    }

    public IReadOnlyList<FtdiDeviceInfo> GetDeviceList() => Devices.ToList();
}

internal sealed class FakeFtdiBus
{
    private readonly ConcurrentDictionary<string, FakeEnOceanFtdiDevice> _devicesBySerial = new(StringComparer.OrdinalIgnoreCase);

    public FakeFtdiDeviceEnumerator Enumerator { get; } = new();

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

    public IFtdiDevice CreateRouter() => new RoutingFakeFtdiDevice(_devicesBySerial);

    private sealed class RoutingFakeFtdiDevice : IFtdiDevice
    {
        private readonly ConcurrentDictionary<string, FakeEnOceanFtdiDevice> _devices;
        private FakeEnOceanFtdiDevice? _target;

        public RoutingFakeFtdiDevice(ConcurrentDictionary<string, FakeEnOceanFtdiDevice> devices)
        {
            _devices = devices;
        }

        public bool IsOpen => _target?.IsOpen ?? false;

        public FTDI.FT_STATUS OpenBySerialNumber(string serialNumber)
        {
            if (!_devices.TryGetValue(serialNumber, out var dev))
                return FTDI.FT_STATUS.FT_DEVICE_NOT_FOUND;
            _target = dev;
            return dev.OpenBySerialNumber(serialNumber);
        }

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

internal sealed class FakeAtFtdiDevice : IFtdiDevice
{
    private readonly object _lock = new();
    private readonly Queue<byte> _rx = new();
    private readonly StringBuilder _txLine = new();
    private readonly string _serial;
    private readonly string _infoText;
    private readonly string _versionText;

    public bool IsOpen { get; private set; }
    public uint ConfiguredBaudRate { get; private set; }

    public FakeAtFtdiDevice(string serial, string infoText, string versionText)
    {
        _serial = serial;
        _infoText = infoText;
        _versionText = versionText;
    }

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

    public FTDI.FT_STATUS GetRxBytesAvailable(ref uint rxQueue)
    {
        lock (_lock) rxQueue = (uint)_rx.Count;
        return FTDI.FT_STATUS.FT_OK;
    }

    public FTDI.FT_STATUS GetTxBytesWaiting(ref uint txQueue) { txQueue = 0; return FTDI.FT_STATUS.FT_OK; }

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

    public void Dispose() => Close();
}

