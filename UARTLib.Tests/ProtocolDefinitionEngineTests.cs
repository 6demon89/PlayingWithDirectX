// ============================================================================
// File: ProtocolDefinitionEngineTests.cs
// Purpose: Unit and integration tests for the JSON-driven Protocol Definition
//          Engine (ProtocolDefinitionLoader, ProtocolFrameCodec,
//          ProtocolStreamParser, ProtocolPacketDecoder), verifying built-in
//          JSON profiles, Dolphin Non-ERP packets, dynamic FTDI chip/VID
//          filtering, AT-command UART devices, custom CRC-16 Modbus binary
//          framing, and runtime hot-swapping inside FtdiUartManager.
// ============================================================================

using System.Text;
using FTD2XX_NET;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UARTLib;
using UARTLib.Protocols;

namespace UARTLib.Tests;

/// <summary>
/// MSTest suite verifying the generic JSON protocol engine across EnOcean Dolphin,
/// AT-command UART modems, and custom binary protocols.
/// </summary>
[TestClass]
public class ProtocolDefinitionEngineTests
{
    /// <summary>
    /// Short timeout and polling values so simulated protocol probes complete rapidly.
    /// </summary>
    private static FtdiSnifferOptions FastOptions => new()
    {
        ProbeTimeout = TimeSpan.FromMilliseconds(250),
        DefaultCommandTimeout = TimeSpan.FromMilliseconds(500),
        ProbeRetries = 2,
        PollIntervalMs = 1
    };

    /// <summary>
    /// Verifies that all three built-in JSON protocol profiles load, pass schema validation
    /// with zero errors, round-trip through JSON serialization/deserialization, and appear
    /// in <see cref="ProtocolDefinitionLoader.DiscoverProfiles"/>.
    /// </summary>
    [TestMethod]
    public void BuiltInJsonProfiles_LoadValidateAndRoundTripCleanly()
    {
        // Arrange: Built-in profile IDs embedded/shipped with UARTLib.
        string[] profileIds =
        {
            ProtocolDefinitionLoader.DefaultBuiltInProfileId,
            ProtocolDefinitionLoader.NonErpBuiltInProfileId,
            ProtocolDefinitionLoader.GenericAtBuiltInProfileId
        };

        // Act & Assert: Load, validate, serialize back to JSON, and reload each profile.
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

        // Assert: Profile discovery finds at least the 3 built-in profiles.
        var discovered = ProtocolDefinitionLoader.DiscoverProfiles();
        Assert.IsTrue(discovered.Count >= 3);
    }

    /// <summary>
    /// Verifies that the Dolphin Non-ERP JSON profile exposes non-ERP commands/tags,
    /// probes all 9 EnOcean hardware families, and encodes/decodes non-ERP ESP3 packets
    /// (Events, Command24, IEEE 802.15.4).
    /// </summary>
    [TestMethod]
    public void DolphinNonErpJsonProfile_ProbesAllDolphinFamiliesAndDecodesNonErpPackets()
    {
        // Arrange: Load the built-in non-ERP Dolphin JSON profile and inspect its tags & catalog size.
        var nonErp = ProtocolDefinitionLoader.LoadBuiltIn(ProtocolDefinitionLoader.NonErpBuiltInProfileId);

        Assert.IsTrue(nonErp.HasTag("dolphin"));
        Assert.IsTrue(nonErp.HasTag("non-erp"));
        Assert.IsFalse(nonErp.HasTag("erp1"));
        Assert.IsFalse(nonErp.HasTag("erp2"));
        Assert.AreEqual(16, nonErp.Hardware.SupportedFtdiChips.Count);
        Assert.IsTrue(nonErp.Commands.Count >= 55); // 44 common + 8 smart ack + reman + config + 802.15.4 + cmd24

        // Arrange: Test all 9 EnOcean USB/TCM hardware profiles against this non-ERP definition.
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

        // Act & Assert: Each fake dongle must open and report nonErp.Id as its active ProtocolId.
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

        // Arrange: Instantiate generic JSON-driven decoder and codec for non-ERP packet tests.
        // Decode non-ERP packets: Event, SmartAck, RemoteMan, IEEE 802.15.4, Command24
        var decoder = new ProtocolPacketDecoder(nonErp);
        var codec = new ProtocolFrameCodec(nonErp);

        // Act & Assert 1: ESP3 Event frame (CO_READY) decodes via JSON packet rules.
        var eventFrame = new ProtocolFrame
        {
            ProtocolId = nonErp.Id,
            PacketType = (byte)Esp3PacketType.Event,
            Data = new byte[] { (byte)Esp3EventCode.CoReady, 0x00 }
        };
        StringAssert.Contains(decoder.Decode(eventFrame).Summary, "CO_READY");

        // Act & Assert 2: Build a 2.4 GHz Command24 packet from JSON command definition (`var (txFrame, wire)` deconstructs a 2-tuple).
        var cmd24 = nonErp.FindCommand("command24_set_channel");
        Assert.IsNotNull(cmd24);
        var (txFrame, wire) = codec.BuildCommand(cmd24, new byte[] { 0x10 });
        Assert.AreEqual((byte)0x55, wire[0]);
        StringAssert.Contains(decoder.Decode(txFrame, "TX").Summary, "SET_CHANNEL");

        // Act & Assert 3: Decode an IEEE 802.15.4 radio frame with 55 (-55 dBm) RSSI in OptionalData.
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

    /// <summary>
    /// Verifies that <see cref="DeviceMonitorService"/> dynamically updates its USB Vendor ID,
    /// FTDI chip type, and description filters when <see cref="DeviceMonitorService.SetProtocolDefinition"/>
    /// switches to a custom JSON protocol profile.
    /// </summary>
    [TestMethod]
    public void DeviceMonitorService_DynamicallyFiltersFtdiChipsAndUsbIds_FromLoadedJson()
    {
        // Arrange: Populate fake enumerator with 3 EnOcean devices and 1 "Custom Telemetry Dongle".
        var enumerator = new FakeFtdiDeviceEnumerator();
        enumerator.Devices.AddRange(new[]
        {
            new FtdiDeviceInfo("FT_232R", "EnOcean USB 300", FTDI.FT_DEVICE.FT_DEVICE_232R, 1, 1, 0),
            new FtdiDeviceInfo("FT_X515", "EnOcean USB 515", FTDI.FT_DEVICE.FT_DEVICE_X_SERIES, 2, 2, 0),
            new FtdiDeviceInfo("FT_XOTHER", "Custom Telemetry Dongle", FTDI.FT_DEVICE.FT_DEVICE_X_SERIES, 3, 3, 0),
            new FtdiDeviceInfo("FT_2232H", "EnOcean EOP 350", FTDI.FT_DEVICE.FT_DEVICE_2232H, 4, 4, 0),
        });

        // Assert: Under Dolphin non-ERP profile, all 4 FTDI chips match.
        using var monitor = new DeviceMonitorService(enumerator, ProtocolDefinitionLoader.LoadBuiltIn(ProtocolDefinitionLoader.NonErpBuiltInProfileId));
        Assert.AreEqual(4, monitor.GetConnectedFtdiDevices().Count);
        Assert.IsTrue(monitor.IsSupportedDeviceId(@"USB\VID_0403&PID_6001\FT_232R"));

        // Arrange: C# raw string literal (`""" ... """`) defines an inline JSON profile with strict hardware filters.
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

        // Act: Apply the custom JSON protocol definition at runtime.
        monitor.SetProtocolDefinition(ProtocolDefinitionLoader.LoadFromJson(customJson));

        // Assert: Only FT_XOTHER matches now, and PnP ID matching switches from VID_0403 to VID_1234.
        var filtered = monitor.GetConnectedFtdiDevices();
        Assert.AreEqual(1, filtered.Count);
        Assert.AreEqual("FT_XOTHER", filtered[0].SerialNumber);
        Assert.IsFalse(monitor.IsSupportedDeviceId(@"USB\VID_0403&PID_6001\FT_232R"));
        Assert.IsTrue(monitor.IsSupportedDeviceId(@"USB\VID_1234&PID_0001\FT_XOTHER"));
    }

    /// <summary>
    /// Verifies end-to-end opening, 115200 baud configuration, AT probe (<c>ATI</c>), and
    /// <c>AT+VER</c> command execution using the built-in <c>generic-at-uart</c> JSON profile
    /// against <see cref="FakeAtFtdiDevice"/>.
    /// </summary>
    [TestMethod]
    public async Task GenericAtUartJsonProfile_EndToEndProbeCommandsAndPacketDecoding()
    {
        // Arrange: Load the generic AT-command UART profile and create a fake AT modem.
        var atProtocol = ProtocolDefinitionLoader.LoadBuiltIn(ProtocolDefinitionLoader.GenericAtBuiltInProfileId);
        var fake = new FakeAtFtdiDevice("FT_AT_01", "ACME-AT-Bridge v1.2", "FW 2.4.0");

        // Act: Open the fake AT device using the AT protocol definition.
        using var sniffer = new FtdiUartSniffer(fake, FastOptions, atProtocol);
        var device = sniffer.OpenBySerialNumber("FT_AT_01");

        // Assert: Verify 115200 baud was applied and ATI response populated AppDescription.
        Assert.IsNotNull(device);
        Assert.AreEqual(115200u, fake.ConfiguredBaudRate);
        Assert.AreEqual("generic-at-uart", device.ProtocolId);
        Assert.AreEqual("ACME-AT-Bridge v1.2", device.AppDescription);
        Assert.AreEqual("GenericAtUart", device.DeviceFamilyName);

        // Act & Assert: Start streaming and send the JSON-defined `at_version` command (`AT+VER`).
        sniffer.Start();
        var verResp = await sniffer.SendProtocolCommandAsync("at_version");
        Assert.IsNotNull(verResp);
        Assert.AreEqual("FW 2.4.0", verResp.Summary);
    }

    /// <summary>
    /// Verifies that a custom binary protocol defined solely in JSON (length-prefixed framing
    /// with CRC-16 Modbus checksum and scaled big-endian temperature decoding) encodes, parses,
    /// decodes, and rejects corrupted checksums.
    /// </summary>
    [TestMethod]
    public void CustomLengthPrefixedCrc16ModbusProtocol_FramesAndDecodesBinaryPackets()
    {
        // Arrange: Define a custom 2-byte-header + CRC16Modbus binary protocol in JSON.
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

        // Arrange: Construct codec, stream parser, and decoder from the loaded definition.
        var def = ProtocolDefinitionLoader.LoadFromJson(json);
        var codec = new ProtocolFrameCodec(def);
        var parser = new ProtocolStreamParser(def.Communication.Framing, def.Id);
        var decoder = new ProtocolPacketDecoder(def);

        // Act: Encode payload 0x00EB (235 * 0.1 = 23.5 °C) and feed it to the stream parser.
        // 235 * 0.1 = 23.5 °C (0x00EB)
        byte[] wire = codec.EncodeFrame(0x01, new byte[] { 0x00, 0xEB });
        Assert.AreEqual(6, wire.Length); // [Type=1][Len=2][00][EB][CRC16_L][CRC16_H]

        DecodedProtocolPacket? decoded = null;
        parser.FrameReceived += (_, frame) => decoded = decoder.Decode(frame);
        parser.Feed(wire);

        // Assert: Verify temperature formatted as "Temp = 23.5 °C".
        Assert.IsNotNull(decoded);
        Assert.AreEqual("Temp = 23.5 °C", decoded.Summary);

        // Act & Assert: Corrupt the last CRC byte (`^1`) and verify the frame is rejected and counted.
        // Corrupt CRC byte -> must be rejected and counted
        byte[] corrupted = wire.ToArray();
        corrupted[^1] ^= 0xFF;
        decoded = null;
        parser.Feed(corrupted);
        Assert.IsNull(decoded);
        Assert.AreEqual(1, parser.DataChecksumErrors);
    }

    /// <summary>
    /// Verifies that <see cref="FtdiUartManager.LoadProtocolDefinition"/> hot-swaps the active
    /// protocol at runtime—disconnecting previous devices and discovering devices matching the
    /// newly loaded protocol (EnOcean Dolphin -&gt; Generic AT UART).
    /// </summary>
    [TestMethod]
    public void FtdiUartManager_LoadProtocolDefinition_HotSwapsAndDiscoversMatchingDevices()
    {
        // Arrange: Register both an EnOcean USB 515 and an AT Serial Bridge in the fake enumerator.
        var bus = new FakeFtdiBus();
        bus.Register(FakeEnOceanProfile.Usb515("FT_ENOCEAN_1"));
        var atFake = new FakeAtFtdiDevice("FT_AT_1", "AT-Modem", "1.0");
        bus.Enumerator.Devices.Add(new FtdiDeviceInfo("FT_AT_1", "AT Serial Bridge", FTDI.FT_DEVICE.FT_DEVICE_232R, 0x04036001, 9, 0));

        // Arrange: Local function `HybridRouter()` routes "FT_AT_1" to atFake and all others to FakeFtdiBus.
        // Use custom router so FT_AT_1 routes to atFake while FT_ENOCEAN_1 routes to bus
        var busRouter = bus.CreateRouter;
        IFtdiDevice HybridRouter() => new HybridFakeDevice(busRouter(), atFake);

        var nonErp = ProtocolDefinitionLoader.LoadBuiltIn(ProtocolDefinitionLoader.NonErpBuiltInProfileId);
        var atProto = ProtocolDefinitionLoader.LoadBuiltIn(ProtocolDefinitionLoader.GenericAtBuiltInProfileId);

        using var manager = new FtdiUartManager(HybridRouter, bus.Enumerator, FastOptions, nonErp);

        // Act & Assert 1: Initial discovery under Dolphin Non-ERP connects only FT_ENOCEAN_1.
        var enOceanFound = manager.DiscoverAndConnectAllDevices();
        Assert.AreEqual(1, enOceanFound.Count);
        Assert.AreEqual("FT_ENOCEAN_1", enOceanFound[0].SerialNumber);

        // Act & Assert 2: Hot-swap to AT protocol clears existing connections and discovers FT_AT_1.
        // Switch protocol dynamically to generic-at-uart
        manager.LoadProtocolDefinition(atProto);
        Assert.AreEqual(0, manager.ConnectedDeviceCount);

        var atFound = manager.DiscoverAndConnectAllDevices();
        Assert.AreEqual(1, atFound.Count);
        Assert.AreEqual("FT_AT_1", atFound[0].SerialNumber);
        Assert.AreEqual("generic-at-uart", atFound[0].ProtocolId);
    }

    /// <summary>
    /// Helper <see cref="IFtdiDevice"/> router that dispatches <c>FT_AT_1</c> to the fake AT
    /// modem and all other serial numbers to the EnOcean <see cref="FakeFtdiBus"/> router.
    /// </summary>
    private sealed class HybridFakeDevice : IFtdiDevice
    {
        private readonly IFtdiDevice _busDevice;
        private readonly IFtdiDevice _atDevice;
        // `_selected` stays null until OpenBySerialNumber/Index/Location picks the target fake device.
        private IFtdiDevice? _selected;

        /// <summary>Initializes the hybrid router with its two underlying fake device targets.</summary>
        public HybridFakeDevice(IFtdiDevice busDevice, IFtdiDevice atDevice)
        {
            _busDevice = busDevice;
            _atDevice = atDevice;
        }

        /// <summary>Gets whether the selected target device is open (`?? false` defaults null to false).</summary>
        public bool IsOpen => _selected?.IsOpen ?? false;

        /// <summary>Selects the AT fake for "FT_AT_1" or the EnOcean bus device for all other serials.</summary>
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
