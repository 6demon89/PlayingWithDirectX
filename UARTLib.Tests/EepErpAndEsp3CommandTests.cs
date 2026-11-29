// ============================================================================
// File: EepErpAndEsp3CommandTests.cs
// Purpose: Unit tests for high-level EnOcean protocol components:
//          1) Esp3CommandFactory (Common, SmartAck, Remote Management commands,
//             and human-readable packet descriptions)
//          2) ERP1 and ERP2 radio telegram encoding & parsing round-trips
//          3) EepRegistry (EnOcean Equipment Profile decoding for RPS, 1BS,
//             4BS, VLD, UTE teach-in auto-binding, and ERP2 interoperability)
// ============================================================================

using Microsoft.VisualStudio.TestTools.UnitTesting;
using UARTLib;

namespace UARTLib.Tests;

/// <summary>
/// MSTest suite covering ESP3 command construction, ERP1/ERP2 radio telegram framing,
/// EEP profile decoding, and teach-in auto-learning.
/// </summary>
[TestClass]
public class EepErpAndEsp3CommandTests
{
    /// <summary>
    /// Verifies that <see cref="Esp3CommandFactory"/> builds valid ESP3 Common Commands,
    /// SmartAck commands, and Remote Management (REMAN) commands, validates argument lengths,
    /// and formats readable summaries via <see cref="Esp3CommandFactory.DescribePacket"/>.
    /// </summary>
    [TestMethod]
    public void Esp3CommandFactory_BuildsAllCommonSmartAckAndRemoteManagementCommands()
    {
        // Assert: Verify the catalog exposes the full set of standard ESP3 common commands.
        Assert.IsTrue(Esp3CommandFactory.AllCommonCommands.Count >= 30);

        // Act & Assert: Check command opcode (Data[0]) and payload sizes for each common command builder.
        Assert.AreEqual((byte)EnOceanCommonCommand.CoWrSleep, Esp3CommandFactory.Sleep(1000).Data[0]);
        Assert.AreEqual(5, Esp3CommandFactory.Sleep(1000).Data.Length);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoWrReset, Esp3CommandFactory.Reset().Data[0]);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoRdVersion, Esp3CommandFactory.ReadVersion().Data[0]);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoRdSysLog, Esp3CommandFactory.ReadSysLog().Data[0]);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoWrSysLog, Esp3CommandFactory.ResetSysLog().Data[0]);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoWrBist, Esp3CommandFactory.BuiltInSelfTest().Data[0]);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoRdIdBase, Esp3CommandFactory.ReadIdBase().Data[0]);

        // Act & Assert: WriteIdBase expects a 4-byte Base ID (1 command byte + 4 ID bytes = 5 bytes total) and rejects short IDs.
        var wrBase = Esp3CommandFactory.WriteIdBase(new byte[] { 0xFF, 0x80, 0x10, 0x00 });
        Assert.AreEqual((byte)EnOceanCommonCommand.CoWrIdBase, wrBase.Data[0]);
        Assert.AreEqual(5, wrBase.Data.Length);
        Assert.ThrowsException<ArgumentException>(() => Esp3CommandFactory.WriteIdBase(new byte[] { 1, 2 }));

        Assert.AreEqual((byte)EnOceanCommonCommand.CoWrRepeater, Esp3CommandFactory.WriteRepeater(true, 2).Data[0]);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoRdRepeater, Esp3CommandFactory.ReadRepeater().Data[0]);

        // Act & Assert: AddFilter and DeleteFilter require a 4-byte filter value (e.g., 4-byte Sender ID).
        var addFilter = Esp3CommandFactory.AddFilter(Esp3FilterType.DeviceId, new byte[] { 1, 2, 3, 4 }, Esp3FilterKind.ApplyRadio);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoWrFilterAdd, addFilter.Data[0]);
        Assert.AreEqual(7, addFilter.Data.Length);
        Assert.ThrowsException<ArgumentException>(() => Esp3CommandFactory.AddFilter(Esp3FilterType.DeviceId, new byte[] { 1 }, Esp3FilterKind.ApplyRadio));

        var delFilter = Esp3CommandFactory.DeleteFilter(Esp3FilterType.DeviceId, new byte[] { 1, 2, 3, 4 });
        Assert.AreEqual((byte)EnOceanCommonCommand.CoWrFilterDel, delFilter.Data[0]);
        Assert.ThrowsException<ArgumentException>(() => Esp3CommandFactory.DeleteFilter(Esp3FilterType.DeviceId, new byte[] { 1 }));

        // Act & Assert: Remaining filter, maturity, sub-telegram, transceiver mode (named arguments `erp2: true`), and radio config commands.
        Assert.AreEqual((byte)EnOceanCommonCommand.CoWrFilterDelAll, Esp3CommandFactory.DeleteAllFilters().Data[0]);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoWrFilterEnable, Esp3CommandFactory.EnableFilters(true, true).Data[0]);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoRdFilter, Esp3CommandFactory.ReadFilters().Data[0]);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoWrWaitMaturity, Esp3CommandFactory.SetWaitMaturity(true).Data[0]);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoWrSubtel, Esp3CommandFactory.SetSubTelForwarding(true).Data[0]);
        Assert.AreEqual((byte)0x01, Esp3CommandFactory.SetTransceiverMode(erp2: true).Data[1]);
        Assert.AreEqual((byte)0x00, Esp3CommandFactory.SetTransceiverMode(erp2: false).Data[1]);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoRdDutyCycleLimit, Esp3CommandFactory.ReadDutyCycleLimit().Data[0]);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoRdFrequencyInfo, Esp3CommandFactory.ReadFrequencyInfo().Data[0]);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoRdStepCode, Esp3CommandFactory.ReadStepCode().Data[0]);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoSetBaudrate, Esp3CommandFactory.SetBaudrate(1).Data[0]);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoGetNoiseThreshold, Esp3CommandFactory.GetNoiseThreshold().Data[0]);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoSetNoiseThreshold, Esp3CommandFactory.SetNoiseThreshold(0x2E).Data[0]);

        // Act & Assert: SmartAck and Remote Management (REMAN) packet builders.
        // SmartAck & Remote Management
        var sa = Esp3CommandFactory.CreateSmartAckCommand(SmartAckCommandCode.SaWrLearnMode, new byte[] { 0x01, 0x00 });
        Assert.AreEqual(Esp3PacketType.SmartAckCommand, sa.KnownPacketType);
        StringAssert.Contains(Esp3CommandFactory.DescribePacket(sa), "SaWrLearnMode");

        var reman = Esp3CommandFactory.CreateRemoteManagementCommand(
            0x0001, 0x000B, new byte[] { 0xAA, 0xBB },
            new byte[] { 0x01, 0x02, 0x03, 0x04 }, new byte[] { 0xFF, 0x80, 0x00, 0x01 });
        Assert.AreEqual(Esp3PacketType.RemoteManCommand, reman.KnownPacketType);
        Assert.AreEqual(10, reman.OptionalData.Length);
        StringAssert.Contains(Esp3CommandFactory.DescribePacket(reman), "REMAN");

        // Act & Assert: Verify DescribePacket formats Event and Response packets with readable details.
        // Event & Response description
        var evt = new Esp3Packet { PacketType = (byte)Esp3PacketType.Event, Data = new byte[] { (byte)Esp3EventCode.CoReady, 0x00 } };
        StringAssert.Contains(Esp3CommandFactory.DescribePacket(evt), "CoReady");

        var freqResp = new Esp3Packet { PacketType = (byte)Esp3PacketType.Response, Data = new byte[] { 0x00, 0x01, 0x01 } };
        StringAssert.Contains(Esp3CommandFactory.DescribePacket(freqResp), "868.3 MHz");
        StringAssert.Contains(Esp3CommandFactory.DescribePacket(freqResp), "ERP2");

        var baseResp = new Esp3Packet { PacketType = (byte)Esp3PacketType.Response, Data = new byte[] { 0x00, 0xFF, 0x80, 0x00, 0x00 }, OptionalData = new byte[] { 0x0A } };
        StringAssert.Contains(Esp3CommandFactory.DescribePacket(baseResp), "FF800000");

        var dcResp = new Esp3Packet { PacketType = (byte)Esp3PacketType.Response, Data = new byte[] { 0x00, 99, 10, 0x01, 0x68, 0, 0 } };
        StringAssert.Contains(Esp3CommandFactory.DescribePacket(dcResp), "DutyCycle");
    }

    /// <summary>
    /// Verifies encode-then-decode round-trips for ERP1 telegrams and all ERP2 address-control
    /// formats (24-bit originator, 32-bit originator + 32-bit destination, and 48-bit originator),
    /// plus rejection of invalid ERP2 originator lengths.
    /// </summary>
    [TestMethod]
    public void Erp1AndErp2_RoundtripParseAndEncodeAllAddressControls()
    {
        // Arrange: Construct an ERP1 RPS (rocker switch) telegram with sender, status flags, and RSSI.
        // ERP1 roundtrip
        var erp1 = new Erp1Telegram
        {
            Rorg = EnOceanRorg.Rps,
            Payload = new byte[] { 0x30 },
            SenderId = new byte[] { 0x01, 0x02, 0x03, 0x04 },
            Status = 0x31, // T21=1, NU=1, Repeater=1
            SubTelNum = 3,
            DestinationId = new byte[] { 0xFF, 0xFF, 0xFF, 0xFF },
            RssiDbm = -64,
            SecurityLevel = 0
        };
        // Act: Convert to an ESP3 packet and parse it back into an Erp1Telegram (`out var parsedErp1` declares the output variable inline).
        var esp3 = erp1.ToEsp3Packet();
        Assert.IsTrue(Erp1Telegram.TryParse(esp3, out var parsedErp1));
        // Assert: All fields survive the round-trip intact.
        Assert.IsNotNull(parsedErp1);
        Assert.AreEqual(EnOceanRorg.Rps, parsedErp1.Rorg);
        Assert.AreEqual("01020304", parsedErp1.SenderHex);
        Assert.AreEqual(-64, parsedErp1.RssiDbm);
        Assert.IsTrue(parsedErp1.IsT21);
        Assert.IsTrue(parsedErp1.IsNu);
        Assert.AreEqual(1, parsedErp1.RepeaterCount);

        // Act & Assert: ERP2 24-bit originator + ESP3 optional RSSI (byte value 70 means -70 dBm).
        // `p24!` uses the null-forgiving operator because Assert.IsTrue already guaranteed TryParse succeeded.
        // ERP2 24-bit, 32-bit, 32-bit+Dest, 48-bit Originator roundtrips
        var erp2_24 = Erp2Telegram.BuildEsp3Packet(Erp2TelegramType.Rps, new byte[] { 0xAA, 0xBB, 0xCC }, new byte[] { 0x30 }, esp3OptionalData: new byte[] { 0x01, 70 });
        Assert.IsTrue(Erp2Telegram.TryParse(erp2_24, out var p24));
        Assert.AreEqual(Erp2AddressControl.Originator24Bit, p24!.AddressControl);
        Assert.AreEqual("AABBCC", p24.OriginatorHex);
        Assert.AreEqual(EnOceanRorg.Rps, p24.MappedRorg);
        Assert.AreEqual(-70, p24.RssiDbm);

        // Act & Assert: ERP2 32-bit originator with 32-bit destination (used for addressed 4BS telegrams).
        var erp2_32_dest = Erp2Telegram.BuildEsp3Packet(
            Erp2TelegramType.FourBs,
            new byte[] { 0x01, 0x02, 0x03, 0x04 },
            new byte[] { 0x00, 0x7D, 0x7D, 0x0A },
            new byte[] { 0x05, 0x06, 0x07, 0x08 });
        Assert.IsTrue(Erp2Telegram.TryParse(erp2_32_dest, out var p32d));
        Assert.AreEqual(Erp2AddressControl.Originator32BitDestination32Bit, p32d!.AddressControl);
        Assert.AreEqual("01020304", p32d.OriginatorHex);
        Assert.AreEqual("05060708", p32d.DestinationHex);
        Assert.AreEqual(EnOceanRorg.FourBs, p32d.MappedRorg);

        // Act & Assert: ERP2 48-bit originator (e.g. VLD devices with 6-byte address).
        var erp2_48 = Erp2Telegram.BuildEsp3Packet(Erp2TelegramType.Vld, new byte[] { 1, 2, 3, 4, 5, 6 }, new byte[] { 0x01, 0x00, 0x64 });
        Assert.IsTrue(Erp2Telegram.TryParse(erp2_48, out var p48));
        Assert.AreEqual(Erp2AddressControl.Originator48Bit, p48!.AddressControl);
        Assert.AreEqual("010203040506", p48.OriginatorHex);

        // Assert: An invalid 2-byte originator ID must be rejected with ArgumentException.
        // Invalid originator length rejected
        Assert.ThrowsException<ArgumentException>(() =>
            Erp2Telegram.BuildEsp3Packet(Erp2TelegramType.Rps, new byte[] { 1, 2 }, new byte[] { 0x10 }));
    }

    /// <summary>
    /// End-to-end verification of <see cref="EepRegistry"/> across major EnOcean Equipment Profile
    /// families (RPS, 1BS, 4BS, VLD), 4BS &amp; UTE teach-in auto-learning, and unified decoding of
    /// ERP2 telegrams through the same EEP engine.
    /// </summary>
    [TestMethod]
    public void EepRegistry_DecodesAllMajorRps1Bs4BsVldUteAndAutoLearnsProfiles()
    {
        // Arrange: Create an empty EEP registry, a dummy 4-byte sender ID, and ERP1 optional data (RSSI = 60 -> -60 dBm).
        var reg = new EepRegistry();
        var sender = new byte[] { 0x05, 0xAA, 0xBB, 0xCC };
        var opt = new byte[] { 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 60, 0x00 };

        // Act & Assert: 1) RPS (0xF6) variants: default rocker switch, window handle (F6-10-00), and key card (F6-04-01).
        // 1. RPS Rocker, Key Card, Window Handle
        var rps = reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xF6, new byte[] { 0x10 }, sender, 0x30, opt));
        StringAssert.Contains(rps.Summary, "Pressed (AI)");
        Assert.AreEqual(-60, rps.RssiDbm);

        var handle = reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xF6, new byte[] { 0xD0 }, sender, 0x20, opt), "F6-10-00");
        StringAssert.Contains(handle.Summary, "Tilted");

        var keyCard = reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xF6, new byte[] { 0x70 }, sender, 0x30, opt), "F6-04-01");
        StringAssert.Contains(keyCard.Summary, "Inserted");

        // Act & Assert: 2) 1BS (0xD5) single-byte door/window contact sensor.
        // 2. 1BS Contact
        var contact = reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xD5, new byte[] { 0x09 }, sender, 0x00, opt));
        StringAssert.Contains(contact.Summary, "Closed");

        // Act & Assert: 3) 4BS (0xA5) teach-in telegram automatically binds A5-04-01 to sender "05AABBCC".
        // 3. 4BS Teach-In auto-binds A5-04-01 to sender!
        // Func=0x04 (000100), Type=0x01 (0000001), Mfr=0x00B -> db3=0x10, db2=0x08, db1=0x0B, db0=0x80 (LRN=0, EEP=1)
        var teachIn4Bs = reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xA5, new byte[] { 0x10, 0x08, 0x0B, 0x80 }, sender, 0x00, opt));
        Assert.IsTrue(teachIn4Bs.IsTeachIn);
        Assert.AreEqual("A5-04-01", teachIn4Bs.LearnedProfileId);
        Assert.IsTrue(reg.TryGetSenderProfile("05AABBCC", out var bound));
        Assert.AreEqual("A5-04-01", bound);

        // Act & Assert: Next data telegram from the same sender needs no explicit profile parameter because it was learned above.
        // Subsequent data telegram from same sender auto-decodes as A5-04-01 (Temp + Humidity)
        var a504 = reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xA5, new byte[] { 0x00, 125, 125, 0x0A }, sender, 0x00, opt));
        Assert.AreEqual("A5-04-01", a504.ProfileId);
        StringAssert.Contains(a504.Summary, "20.0 °C");
        StringAssert.Contains(a504.Summary, "50.0 %");

        // Act & Assert: 4) Explicit decoding of additional 4BS sensor/actuator profiles.
        // 4. Additional 4BS profiles (A5-02-05, A5-02-20, A5-04-03, A5-06-01, A5-07-03, A5-08-01, A5-09-04, A5-10-03, A5-12-01, A5-20-01, A5-38-08)
        StringAssert.Contains(reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xA5, new byte[] { 0x00, 0x00, 0x80, 0x08 }, sender), "A5-02-05").Summary, "°C");
        StringAssert.Contains(reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xA5, new byte[] { 0x00, 0x01, 0x90, 0x08 }, sender), "A5-02-20").Summary, "°C");
        StringAssert.Contains(reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xA5, new byte[] { 0x80, 0x02, 0x00, 0x08 }, sender), "A5-04-03").Summary, "Humidity");
        StringAssert.Contains(reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xA5, new byte[] { 0xFF, 0x80, 0x00, 0x09 }, sender), "A5-06-01").Summary, "lx");
        StringAssert.Contains(reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xA5, new byte[] { 0xA0, 0x80, 0x80, 0x88 }, sender), "A5-07-03").Summary, "Occupancy: Yes");
        StringAssert.Contains(reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xA5, new byte[] { 0xA0, 0x80, 0x80, 0x08 }, sender), "A5-08-01").Summary, "Occ: Yes");
        StringAssert.Contains(reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xA5, new byte[] { 0x64, 0x50, 0x64, 0x0A }, sender), "A5-09-04").Summary, "CO2: 800 ppm");
        StringAssert.Contains(reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xA5, new byte[] { 0x00, 0x80, 0x80, 0x08 }, sender), "A5-10-03").Summary, "Setpoint");
        StringAssert.Contains(reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xA5, new byte[] { 0x00, 0x01, 0x00, 0x0C }, sender), "A5-12-01").Summary, "W");
        StringAssert.Contains(reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xA5, new byte[] { 0x32, 0x00, 0x80, 0x08 }, sender), "A5-20-01").Summary, "Valve: 50 %");
        StringAssert.Contains(reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xA5, new byte[] { 0x01, 0x00, 0x00, 0x09 }, sender), "A5-38-08").Summary, "ON");

        // Act & Assert: 5) Variable-Length Data (VLD, 0xD2) actuator, blinds, multi-sensor, and current clamp profiles.
        // 5. VLD profiles (D2-01, D2-05-00, D2-14-41, D2-32-00)
        var d201Payload = EepRegistry.BuildD201SetOutputPayload(channel: 1, outputPercent: 85);
        var d201 = reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xD2, d201Payload, sender), "D2-01-01");
        StringAssert.Contains(d201.Summary, "Ch 1");
        StringAssert.Contains(d201.Summary, "85%");

        StringAssert.Contains(reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xD2, new byte[] { 0x04, 50, 30, 0x00 }, sender), "D2-05-00").Summary, "Blinds Pos=50%");
        StringAssert.Contains(reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xD2, new byte[] { 128, 128, 100, 1, 127, 127, 127, 1 }, sender), "D2-14-41").Summary, "Magnet: Open");
        StringAssert.Contains(reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xD2, new byte[] { 0x00, 0x00, 0x64 }, sender), "D2-32-00").Summary, "10.0 A");

        // Act & Assert: 6) Universal Teach-In (UTE, 0xD4) learns D2-01-0F and builds an acceptance response (0x91).
        // 6. UTE Teach-In auto-binds & builds response
        var uteReq = new byte[] { 0xA0, 0x01, 0x46, 0x00, 0x0F, 0x01, 0xD2 };
        var uteDecoded = reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xD4, uteReq, new byte[] { 0x05, 0x99, 0x88, 0x77 }));
        Assert.IsTrue(uteDecoded.IsTeachIn);
        Assert.AreEqual("D2-01-0F", uteDecoded.LearnedProfileId);

        var uteResp = EepRegistry.BuildUteResponsePayload(uteReq, accepted: true);
        Assert.AreEqual((byte)0x91, uteResp[0]);

        // Act & Assert: 7) An ERP2 4BS frame from the previously learned sender decodes seamlessly via the same registry.
        // 7. ERP2 telegram decoded seamlessly through the same EEP engine!
        var erp2A5 = Erp2Telegram.BuildEsp3Packet(Erp2TelegramType.FourBs, new byte[] { 0x05, 0xAA, 0xBB, 0xCC }, new byte[] { 0x00, 125, 125, 0x0A });
        var erp2Decoded = reg.DecodeEsp3(erp2A5);
        Assert.AreEqual("ERP2", erp2Decoded.Protocol);
        Assert.AreEqual("A5-04-01", erp2Decoded.ProfileId);
        StringAssert.Contains(erp2Decoded.Summary, "20.0 °C");
    }

    /// <summary>
    /// Verifies that ERP2 Extended telegrams encode and parse the Originator ID before the
    /// Extended Telegram Type byte and split payload bytes from trailing optional ERP2 bytes
    /// according to the ERP2 v1.0 specification.
    /// </summary>
    [TestMethod]
    public void Erp2ExtendedTelegram_RoundTripsOriginatorBeforeExtendedType_AndExtractsOptionalDataLength()
    {
        // Arrange: Set up extended header (0x08 -> 2 optional ERP2 bytes) and combined payload + optional data bytes.
        // EnOcean ERP2 Spec v1.0 Section 4.3:
        // Header: AddrCtrl=32-bit(001 << 5 = 0x20) | ExtHeader(0x10) | TelType=Extended(0x0F) => 0x3F
        // ExtendedHeader: Optional data length in bits 3..2 => 2 bytes (0b10 << 2 = 0x08)
        // OriginatorID (4B) comes BEFORE ExtendedTelegramType (1B)!
        byte[] originator = new byte[] { 0x05, 0x11, 0x22, 0x33 };
        byte extHeader = 0x08;
        byte extTelType = 0x21;
        byte[] payloadAndOpt = new byte[] { 0xAA, 0xBB, 0xCC, 0x11, 0x22 }; // payload=AA BB CC, optErp2=11 22

        // Act: Build the extended ESP3 packet and parse it back.
        var pkt = Erp2Telegram.BuildEsp3Packet(
            Erp2TelegramType.Extended,
            originator,
            payloadAndOpt,
            extendedHeader: extHeader,
            extendedTelegramType: extTelType);

        Assert.IsTrue(Erp2Telegram.TryParse(pkt, out var parsed));
        // Assert: Verify header flags, originator order, extended type, and payload vs. optional-data split.
        Assert.IsNotNull(parsed);
        Assert.AreEqual(Erp2TelegramType.Extended, parsed.TelegramType);
        Assert.IsTrue(parsed.HasExtendedHeader);
        Assert.AreEqual(extHeader, parsed.ExtendedHeader);
        Assert.AreEqual("05112233", parsed.OriginatorHex);
        Assert.AreEqual(extTelType, parsed.ExtendedTelegramType);
        CollectionAssert.AreEqual(new byte[] { 0xAA, 0xBB, 0xCC }, parsed.Payload);
        CollectionAssert.AreEqual(new byte[] { 0x11, 0x22 }, parsed.OptionalErp2Data);
    }

    /// <summary>
    /// Verifies that non-radio ESP3 packets (Response, Event, RadioSubTel, CommonCommand) produce
    /// an empty <c>SenderHex</c> rather than misinterpreting arbitrary bytes as a sender address,
    /// and that a truncated 6-byte ERP1 packet (0 payload bytes) fails to parse.
    /// </summary>
    [TestMethod]
    public void DecodeEsp3_NonRadioPackets_AndZeroPayloadErp1_DoNotEmitBogusSenderIds()
    {
        // Arrange: Registry instance used to decode non-radio packets.
        var reg = new EepRegistry();

        // Act & Assert: 33-byte CO_RD_VERSION response must not yield a bogus sender ID.
        var versionResp = new Esp3Packet
        {
            PacketType = (byte)Esp3PacketType.Response,
            Data = new byte[33]
        };
        versionResp.Data[0] = 0x00;
        versionResp.Data[9] = 0x01;
        versionResp.Data[10] = 0x99;
        Assert.AreEqual(string.Empty, reg.DecodeEsp3(versionResp).SenderHex);

        // Act & Assert: 1-byte OK response has no sender ID.
        var okResp = new Esp3Packet
        {
            PacketType = (byte)Esp3PacketType.Response,
            Data = new byte[] { 0x00 }
        };
        Assert.AreEqual(string.Empty, reg.DecodeEsp3(okResp).SenderHex);

        // Act & Assert: Event packet (CoReady) has no sender ID.
        var evt = new Esp3Packet
        {
            PacketType = (byte)Esp3PacketType.Event,
            Data = new byte[] { (byte)Esp3EventCode.CoReady, 0x00 }
        };
        Assert.AreEqual(string.Empty, reg.DecodeEsp3(evt).SenderHex);

        // Act & Assert: RadioSubTel packet is ignored by radio telegram sender extraction.
        var subTel = new Esp3Packet
        {
            PacketType = (byte)Esp3PacketType.RadioSubTel,
            Data = new byte[] { 0xF6, 0x30, 0x01, 0x02, 0x03, 0x04, 0x30 }
        };
        Assert.AreEqual(string.Empty, reg.DecodeEsp3(subTel).SenderHex);

        // Act & Assert: Outbound CommonCommand packet has no sender ID.
        var cmd = Esp3CommandFactory.ReadVersion();
        Assert.AreEqual(string.Empty, reg.DecodeEsp3(cmd).SenderHex);

        // Act & Assert: Minimum valid ERP1 packet needs RORG(1) + Payload(>=1) + Sender(4) + Status(1) = 7 bytes;
        // `_` discards the unused out parameter in `out _`.
        // 6-byte RadioErp1 has zero payload bytes and must not parse as valid ERP1
        var shortErp1 = new Esp3Packet
        {
            PacketType = (byte)Esp3PacketType.RadioErp1,
            Data = new byte[] { 0xF6, 0x01, 0x02, 0x03, 0x04, 0x30 }
        };
        Assert.IsFalse(Erp1Telegram.TryParse(shortErp1, out _));
    }
}

