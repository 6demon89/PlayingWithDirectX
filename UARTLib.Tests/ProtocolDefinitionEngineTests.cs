using System.Text;
using FTD2XX_NET;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UARTLib;
using UARTLib.Protocols;

namespace UARTLib.Tests;

[TestClass]
public class ProtocolDefinitionEngineTests
{
    private static FtdiSnifferOptions FastOptions => new()
    {
        ProbeTimeout = TimeSpan.FromMilliseconds(250),
        DefaultCommandTimeout = TimeSpan.FromMilliseconds(500),
        ProbeRetries = 2,
        PollIntervalMs = 1
    };

    [TestMethod]
    public void BuiltInJsonProfiles_LoadValidateAndRoundTripCleanly()
    {
        string[] profileIds =
        {
            ProtocolDefinitionLoader.DefaultBuiltInProfileId,
            ProtocolDefinitionLoader.NonErpBuiltInProfileId,
            ProtocolDefinitionLoader.GenericAtBuiltInProfileId
        };

        foreach (string id in profileIds)
        {
            var def = ProtocolDefinitionLoader.LoadBuiltIn(id);
            Assert.AreEqual(id, def.Id);
            Assert.AreEqual(0, ProtocolDefinitionLoader.Validate(def).Count, $"Validation failed for {id}");

            string json = ProtocolDefinitionLoader.SerializeToJson(def);
            var roundTripped = ProtocolDefinitionLoader.LoadFromJson(json);
            Assert.AreEqual(def.Id, roundTripped.Id);
            Assert.AreEqual(def.Commands.Count, roundTripped.Commands.Count);
            Assert.AreEqual(def.Packets.Count, roundTripped.Packets.Count);
            Assert.AreEqual(def.Hardware.SupportedFtdiChips.Count, roundTripped.Hardware.SupportedFtdiChips.Count);
        }

        var discovered = ProtocolDefinitionLoader.DiscoverProfiles();
        Assert.IsTrue(discovered.Count >= 3);
    }

    [TestMethod]
    public void DolphinNonErpJsonProfile_ProbesAllDolphinFamiliesAndDecodesNonErpPackets()
    {
        var nonErp = ProtocolDefinitionLoader.LoadBuiltIn(ProtocolDefinitionLoader.NonErpBuiltInProfileId);

        Assert.IsTrue(nonErp.HasTag("dolphin"));
        Assert.IsTrue(nonErp.HasTag("non-erp"));
        Assert.IsFalse(nonErp.HasTag("erp1"));
        Assert.IsFalse(nonErp.HasTag("erp2"));
        Assert.AreEqual(16, nonErp.Hardware.SupportedFtdiChips.Count);
        Assert.IsTrue(nonErp.Commands.Count >= 55); // 44 common + 8 smart ack + reman + config + 802.15.4 + cmd24

        // Probe all 9 Dolphin hardware profiles through the pure non-ERP JSON definition
        var profiles = new[]
        {
            (FakeEnOceanProfile.Usb300(), EnOceanDeviceFamily.Usb300),
            (FakeEnOceanProfile.Usb300U(), EnOceanDeviceFamily.Usb300U),
            (FakeEnOceanProfile.Usb300C(), EnOceanDeviceFamily.Usb300C),
            (FakeEnOceanProfile.Usb300Db(), EnOceanDeviceFamily.Usb300Db),
            (FakeEnOceanProfile.Usb310(), EnOceanDeviceFamily.Usb310),
            (FakeEnOceanProfile.Usb400J(), EnOceanDeviceFamily.Usb400J),
            (FakeEnOceanProfile.Usb500U(), EnOceanDeviceFamily.Usb500U),
            (FakeEnOceanProfile.Usb515(), EnOceanDeviceFamily.Usb515),
            (FakeEnOceanProfile.Eop350(), EnOceanDeviceFamily.Eop350),
        };

        foreach (var (hw, expectedFamily) in profiles)
        {
            var fake = new FakeEnOceanFtdiDevice(hw);
            using var sniffer = new FtdiUartSniffer(fake, FastOptions, nonErp);
            var dongle = sniffer.OpenBySerialNumber(hw.SerialNumber);

            Assert.IsNotNull(dongle, $"Failed to open {hw.FtdiDescription} under non-ERP profile");
            Assert.AreEqual(nonErp.Id, dongle.ProtocolId);
            Assert.AreEqual(expectedFamily, dongle.DeviceFamily);
            Assert.IsTrue(dongle.Supported);
        }

        // Decode non-ERP packets: Event, SmartAck, RemoteMan, IEEE 802.15.4, Command24
        var decoder = new ProtocolPacketDecoder(nonErp);
        var codec = new ProtocolFrameCodec(nonErp);

        var eventFrame = new ProtocolFrame
        {
            ProtocolId = nonErp.Id,
            PacketType = (byte)Esp3PacketType.Event,
            Data = new byte[] { (byte)Esp3EventCode.CoReady, 0x00 }
        };
        StringAssert.Contains(decoder.Decode(eventFrame).Summary, "CO_READY");

        var cmd24 = nonErp.FindCommand("command24_set_channel");
        Assert.IsNotNull(cmd24);
        var (txFrame, wire) = codec.BuildCommand(cmd24, new byte[] { 0x10 });
        Assert.AreEqual((byte)0x55, wire[0]);
        StringAssert.Contains(decoder.Decode(txFrame, "TX").Summary, "SET_CHANNEL");

        var ieee802154 = new ProtocolFrame
        {
            ProtocolId = nonErp.Id,
            PacketType = (byte)Esp3PacketType.Radio802154,
            Data = new byte[] { 0x41, 0x88, 0x07, 0xCA, 0xFE, 0x01, 0x02 },
            OptionalData = new byte[] { 55 }
        };
        var decoded802154 = decoder.Decode(ieee802154);
        Assert.AreEqual(-55, decoded802154.RssiDbm);
        StringAssert.Contains(decoded802154.Summary, "802.15.4 Seq=7");
    }

    [TestMethod]
    public void DeviceMonitorService_DynamicallyFiltersFtdiChipsAndUsbIds_FromLoadedJson()
    {
        var enumerator = new FakeFtdiDeviceEnumerator();
        enumerator.Devices.AddRange(new[]
        {
            new FtdiDeviceInfo("FT_232R", "EnOcean USB 300", FTDI.FT_DEVICE.FT_DEVICE_232R, 1, 1, 0),
            new FtdiDeviceInfo("FT_X515", "EnOcean USB 515", FTDI.FT_DEVICE.FT_DEVICE_X_SERIES, 2, 2, 0),
            new FtdiDeviceInfo("FT_XOTHER", "Custom Telemetry Dongle", FTDI.FT_DEVICE.FT_DEVICE_X_SERIES, 3, 3, 0),
            new FtdiDeviceInfo("FT_2232H", "EnOcean EOP 350", FTDI.FT_DEVICE.FT_DEVICE_2232H, 4, 4, 0),
        });

        using var monitor = new DeviceMonitorService(enumerator, ProtocolDefinitionLoader.LoadBuiltIn(ProtocolDefinitionLoader.NonErpBuiltInProfileId));
        Assert.AreEqual(4, monitor.GetConnectedFtdiDevices().Count);
        Assert.IsTrue(monitor.IsSupportedDeviceId(@"USB\VID_0403&PID_6001\FT_232R"));

        // Switch observer to a strict custom JSON profile targeting only FT_DEVICE_X_SERIES + VID_1234 + "Custom Telemetry"
        var customJson = """
        {
          "id": "custom-telemetry",
          "name": "Custom Telemetry Dongle",
          "hardware": {
            "vendorIdTokens": ["VID_1234"],
            "supportedFtdiChips": ["FT_DEVICE_X_SERIES"],
            "descriptionContainsAny": ["Custom Telemetry"]
          },
          "communication": {
            "uart": { "baudRate": 115200, "dataBits": 8, "stopBits": 1, "parity": "None", "flowControl": "None" },
            "framing": { "mode": "Delimiter", "delimiterHex": "0D0A" }
          },
          "identification": { "requireProbeSuccess": false }
        }
        """;

        monitor.SetProtocolDefinition(ProtocolDefinitionLoader.LoadFromJson(customJson));

        var filtered = monitor.GetConnectedFtdiDevices();
        Assert.AreEqual(1, filtered.Count);
        Assert.AreEqual("FT_XOTHER", filtered[0].SerialNumber);
        Assert.IsFalse(monitor.IsSupportedDeviceId(@"USB\VID_0403&PID_6001\FT_232R"));
        Assert.IsTrue(monitor.IsSupportedDeviceId(@"USB\VID_1234&PID_0001\FT_XOTHER"));
    }

    [TestMethod]
    public async Task GenericAtUartJsonProfile_EndToEndProbeCommandsAndPacketDecoding()
    {
        var atProtocol = ProtocolDefinitionLoader.LoadBuiltIn(ProtocolDefinitionLoader.GenericAtBuiltInProfileId);
        var fake = new FakeAtFtdiDevice("FT_AT_01", "ACME-AT-Bridge v1.2", "FW 2.4.0");

        using var sniffer = new FtdiUartSniffer(fake, FastOptions, atProtocol);
        var device = sniffer.OpenBySerialNumber("FT_AT_01");

        Assert.IsNotNull(device);
        Assert.AreEqual(115200u, fake.ConfiguredBaudRate);
        Assert.AreEqual("generic-at-uart", device.ProtocolId);
        Assert.AreEqual("ACME-AT-Bridge v1.2", device.AppDescription);
        Assert.AreEqual("GenericAtUart", device.DeviceFamilyName);

        sniffer.Start();
        var verResp = await sniffer.SendProtocolCommandAsync("at_version");
        Assert.IsNotNull(verResp);
        Assert.AreEqual("FW 2.4.0", verResp.Summary);
    }

    [TestMethod]
    public void CustomLengthPrefixedCrc16ModbusProtocol_FramesAndDecodesBinaryPackets()
    {
        string json = """
        {
          "id": "modbus-sensor-bin",
          "name": "Custom Binary Sensor Protocol",
          "hardware": {
            "vendorIdTokens": ["VID_0403"],
            "supportedFtdiChips": ["FT_DEVICE_X_SERIES"]
          },
          "communication": {
            "uart": { "baudRate": 38400, "dataBits": 8, "stopBits": 1, "parity": "None", "flowControl": "None" },
            "framing": {
              "mode": "LengthPrefixed",
              "headerLength": 2,
              "packetTypeField": { "offset": 0, "length": 1 },
              "dataLengthField": { "offset": 1, "length": 1 },
              "headerChecksum": { "algorithm": "None" },
              "dataChecksum": { "algorithm": "Crc16Modbus" },
              "requireNonZeroPayload": true,
              "responsePacketType": 2
            }
          },
          "identification": { "requireProbeSuccess": false },
          "packets": [
            {
              "id": "temp_reading",
              "name": "Temperature Frame",
              "priority": 50,
              "match": { "packetType": 1, "exactDataLength": 2 },
              "fields": [
                { "name": "Temperature", "source": "data", "byteOffset": 0, "byteLength": 2, "encoding": "scaled", "endianness": "big", "scale": 0.1, "format": "F1", "unit": "°C" }
              ],
              "summaryTemplate": "Temp = {Temperature} °C"
            }
          ]
        }
        """;

        var def = ProtocolDefinitionLoader.LoadFromJson(json);
        var codec = new ProtocolFrameCodec(def);
        var parser = new ProtocolStreamParser(def.Communication.Framing, def.Id);
        var decoder = new ProtocolPacketDecoder(def);

        // 235 * 0.1 = 23.5 °C (0x00EB)
        byte[] wire = codec.EncodeFrame(0x01, new byte[] { 0x00, 0xEB });
        Assert.AreEqual(6, wire.Length); // [Type=1][Len=2][00][EB][CRC16_L][CRC16_H]

        DecodedProtocolPacket? decoded = null;
        parser.FrameReceived += (_, frame) => decoded = decoder.Decode(frame);
        parser.Feed(wire);

        Assert.IsNotNull(decoded);
        Assert.AreEqual("Temp = 23.5 °C", decoded.Summary);

        // Corrupt CRC byte -> must be rejected and counted
        byte[] corrupted = wire.ToArray();
        corrupted[^1] ^= 0xFF;
        decoded = null;
        parser.Feed(corrupted);
        Assert.IsNull(decoded);
        Assert.AreEqual(1, parser.DataChecksumErrors);
    }

    [TestMethod]
    public void FtdiUartManager_LoadProtocolDefinition_HotSwapsAndDiscoversMatchingDevices()
    {
        var bus = new FakeFtdiBus();
        bus.Register(FakeEnOceanProfile.Usb515("FT_ENOCEAN_1"));
        var atFake = new FakeAtFtdiDevice("FT_AT_1", "AT-Modem", "1.0");
        bus.Enumerator.Devices.Add(new FtdiDeviceInfo("FT_AT_1", "AT Serial Bridge", FTDI.FT_DEVICE.FT_DEVICE_232R, 0x04036001, 9, 0));

        // Use custom router so FT_AT_1 routes to atFake while FT_ENOCEAN_1 routes to bus
        var busRouter = bus.CreateRouter;
        IFtdiDevice HybridRouter() => new HybridFakeDevice(busRouter(), atFake);

        var nonErp = ProtocolDefinitionLoader.LoadBuiltIn(ProtocolDefinitionLoader.NonErpBuiltInProfileId);
        var atProto = ProtocolDefinitionLoader.LoadBuiltIn(ProtocolDefinitionLoader.GenericAtBuiltInProfileId);

        using var manager = new FtdiUartManager(HybridRouter, bus.Enumerator, FastOptions, nonErp);

        var enOceanFound = manager.DiscoverAndConnectAllDevices();
        Assert.AreEqual(1, enOceanFound.Count);
        Assert.AreEqual("FT_ENOCEAN_1", enOceanFound[0].SerialNumber);

        // Switch protocol dynamically to generic-at-uart
        manager.LoadProtocolDefinition(atProto);
        Assert.AreEqual(0, manager.ConnectedDeviceCount);

        var atFound = manager.DiscoverAndConnectAllDevices();
        Assert.AreEqual(1, atFound.Count);
        Assert.AreEqual("FT_AT_1", atFound[0].SerialNumber);
        Assert.AreEqual("generic-at-uart", atFound[0].ProtocolId);
    }

    private sealed class HybridFakeDevice : IFtdiDevice
    {
        private readonly IFtdiDevice _busDevice;
        private readonly IFtdiDevice _atDevice;
        private IFtdiDevice? _selected;

        public HybridFakeDevice(IFtdiDevice busDevice, IFtdiDevice atDevice)
        {
            _busDevice = busDevice;
            _atDevice = atDevice;
        }

        public bool IsOpen => _selected?.IsOpen ?? false;

        public FTDI.FT_STATUS OpenBySerialNumber(string serialNumber)
        {
            if (string.Equals(serialNumber, "FT_AT_1", StringComparison.OrdinalIgnoreCase))
            {
                _selected = _atDevice;
                return _atDevice.OpenBySerialNumber(serialNumber);
            }
            _selected = _busDevice;
            return _busDevice.OpenBySerialNumber(serialNumber);
        }

        public FTDI.FT_STATUS OpenByIndex(uint index) => _busDevice.OpenByIndex(index);
        public FTDI.FT_STATUS OpenByLocation(uint location) => _busDevice.OpenByLocation(location);
        public FTDI.FT_STATUS Close() => _selected?.Close() ?? FTDI.FT_STATUS.FT_OK;
        public FTDI.FT_STATUS ResetDevice() => _selected?.ResetDevice() ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS Purge(uint mask) => _selected?.Purge(mask) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS SetBaudRate(uint baudRate) => _selected?.SetBaudRate(baudRate) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS SetDataCharacteristics(byte dataBits, byte stopBits, byte parity) => _selected?.SetDataCharacteristics(dataBits, stopBits, parity) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS SetFlowControl(ushort flowControl, byte xon, byte xoff) => _selected?.SetFlowControl(flowControl, xon, xoff) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS SetTimeouts(uint readTimeout, uint writeTimeout) => _selected?.SetTimeouts(readTimeout, writeTimeout) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS SetLatency(byte latency) => _selected?.SetLatency(latency) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS GetSerialNumber(out string serialNumber) { serialNumber = string.Empty; return _selected?.GetSerialNumber(out serialNumber) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED; }
        public FTDI.FT_STATUS GetDescription(out string description) { description = string.Empty; return _selected?.GetDescription(out description) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED; }
        public FTDI.FT_STATUS GetDeviceType(ref FTDI.FT_DEVICE deviceType) => _selected?.GetDeviceType(ref deviceType) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS GetRxBytesAvailable(ref uint rxQueue) => _selected?.GetRxBytesAvailable(ref rxQueue) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS GetTxBytesWaiting(ref uint txQueue) => _selected?.GetTxBytesWaiting(ref txQueue) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS Read(byte[] dataBuffer, uint numBytesToRead, ref uint numBytesRead) => _selected?.Read(dataBuffer, numBytesToRead, ref numBytesRead) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public FTDI.FT_STATUS Write(byte[] dataBuffer, int numBytesToWrite, ref uint numBytesWritten) => _selected?.Write(dataBuffer, numBytesToWrite, ref numBytesWritten) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
        public void Dispose() => _selected?.Dispose();
    }
}
