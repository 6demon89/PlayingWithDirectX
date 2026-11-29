using Microsoft.VisualStudio.TestTools.UnitTesting;
using UARTLib;

namespace UARTLib.Tests;

[TestClass]
public class EepErpAndEsp3CommandTests
{
    [TestMethod]
    public void Esp3CommandFactory_BuildsAllCommonSmartAckAndRemoteManagementCommands()
    {
        Assert.IsTrue(Esp3CommandFactory.AllCommonCommands.Count >= 30);

        Assert.AreEqual((byte)EnOceanCommonCommand.CoWrSleep, Esp3CommandFactory.Sleep(1000).Data[0]);
        Assert.AreEqual(5, Esp3CommandFactory.Sleep(1000).Data.Length);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoWrReset, Esp3CommandFactory.Reset().Data[0]);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoRdVersion, Esp3CommandFactory.ReadVersion().Data[0]);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoRdSysLog, Esp3CommandFactory.ReadSysLog().Data[0]);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoWrSysLog, Esp3CommandFactory.ResetSysLog().Data[0]);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoWrBist, Esp3CommandFactory.BuiltInSelfTest().Data[0]);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoRdIdBase, Esp3CommandFactory.ReadIdBase().Data[0]);

        var wrBase = Esp3CommandFactory.WriteIdBase(new byte[] { 0xFF, 0x80, 0x10, 0x00 });
        Assert.AreEqual((byte)EnOceanCommonCommand.CoWrIdBase, wrBase.Data[0]);
        Assert.AreEqual(5, wrBase.Data.Length);
        Assert.ThrowsException<ArgumentException>(() => Esp3CommandFactory.WriteIdBase(new byte[] { 1, 2 }));

        Assert.AreEqual((byte)EnOceanCommonCommand.CoWrRepeater, Esp3CommandFactory.WriteRepeater(true, 2).Data[0]);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoRdRepeater, Esp3CommandFactory.ReadRepeater().Data[0]);

        var addFilter = Esp3CommandFactory.AddFilter(Esp3FilterType.DeviceId, new byte[] { 1, 2, 3, 4 }, Esp3FilterKind.ApplyRadio);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoWrFilterAdd, addFilter.Data[0]);
        Assert.AreEqual(7, addFilter.Data.Length);
        Assert.ThrowsException<ArgumentException>(() => Esp3CommandFactory.AddFilter(Esp3FilterType.DeviceId, new byte[] { 1 }, Esp3FilterKind.ApplyRadio));

        var delFilter = Esp3CommandFactory.DeleteFilter(Esp3FilterType.DeviceId, new byte[] { 1, 2, 3, 4 });
        Assert.AreEqual((byte)EnOceanCommonCommand.CoWrFilterDel, delFilter.Data[0]);
        Assert.ThrowsException<ArgumentException>(() => Esp3CommandFactory.DeleteFilter(Esp3FilterType.DeviceId, new byte[] { 1 }));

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

    [TestMethod]
    public void Erp1AndErp2_RoundtripParseAndEncodeAllAddressControls()
    {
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
        var esp3 = erp1.ToEsp3Packet();
        Assert.IsTrue(Erp1Telegram.TryParse(esp3, out var parsedErp1));
        Assert.IsNotNull(parsedErp1);
        Assert.AreEqual(EnOceanRorg.Rps, parsedErp1.Rorg);
        Assert.AreEqual("01020304", parsedErp1.SenderHex);
        Assert.AreEqual(-64, parsedErp1.RssiDbm);
        Assert.IsTrue(parsedErp1.IsT21);
        Assert.IsTrue(parsedErp1.IsNu);
        Assert.AreEqual(1, parsedErp1.RepeaterCount);

        // ERP2 24-bit, 32-bit, 32-bit+Dest, 48-bit Originator roundtrips
        var erp2_24 = Erp2Telegram.BuildEsp3Packet(Erp2TelegramType.Rps, new byte[] { 0xAA, 0xBB, 0xCC }, new byte[] { 0x30 }, esp3OptionalData: new byte[] { 0x01, 70 });
        Assert.IsTrue(Erp2Telegram.TryParse(erp2_24, out var p24));
        Assert.AreEqual(Erp2AddressControl.Originator24Bit, p24!.AddressControl);
        Assert.AreEqual("AABBCC", p24.OriginatorHex);
        Assert.AreEqual(EnOceanRorg.Rps, p24.MappedRorg);
        Assert.AreEqual(-70, p24.RssiDbm);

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

        var erp2_48 = Erp2Telegram.BuildEsp3Packet(Erp2TelegramType.Vld, new byte[] { 1, 2, 3, 4, 5, 6 }, new byte[] { 0x01, 0x00, 0x64 });
        Assert.IsTrue(Erp2Telegram.TryParse(erp2_48, out var p48));
        Assert.AreEqual(Erp2AddressControl.Originator48Bit, p48!.AddressControl);
        Assert.AreEqual("010203040506", p48.OriginatorHex);

        // Invalid originator length rejected
        Assert.ThrowsException<ArgumentException>(() =>
            Erp2Telegram.BuildEsp3Packet(Erp2TelegramType.Rps, new byte[] { 1, 2 }, new byte[] { 0x10 }));
    }

    [TestMethod]
    public void EepRegistry_DecodesAllMajorRps1Bs4BsVldUteAndAutoLearnsProfiles()
    {
        var reg = new EepRegistry();
        var sender = new byte[] { 0x05, 0xAA, 0xBB, 0xCC };
        var opt = new byte[] { 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 60, 0x00 };

        // 1. RPS Rocker, Key Card, Window Handle
        var rps = reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xF6, new byte[] { 0x10 }, sender, 0x30, opt));
        StringAssert.Contains(rps.Summary, "Pressed (AI)");
        Assert.AreEqual(-60, rps.RssiDbm);

        var handle = reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xF6, new byte[] { 0xD0 }, sender, 0x20, opt), "F6-10-00");
        StringAssert.Contains(handle.Summary, "Tilted");

        var keyCard = reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xF6, new byte[] { 0x70 }, sender, 0x30, opt), "F6-04-01");
        StringAssert.Contains(keyCard.Summary, "Inserted");

        // 2. 1BS Contact
        var contact = reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xD5, new byte[] { 0x09 }, sender, 0x00, opt));
        StringAssert.Contains(contact.Summary, "Closed");

        // 3. 4BS Teach-In auto-binds A5-04-01 to sender!
        // Func=0x04 (000100), Type=0x01 (0000001), Mfr=0x00B -> db3=0x10, db2=0x08, db1=0x0B, db0=0x80 (LRN=0, EEP=1)
        var teachIn4Bs = reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xA5, new byte[] { 0x10, 0x08, 0x0B, 0x80 }, sender, 0x00, opt));
        Assert.IsTrue(teachIn4Bs.IsTeachIn);
        Assert.AreEqual("A5-04-01", teachIn4Bs.LearnedProfileId);
        Assert.IsTrue(reg.TryGetSenderProfile("05AABBCC", out var bound));
        Assert.AreEqual("A5-04-01", bound);

        // Subsequent data telegram from same sender auto-decodes as A5-04-01 (Temp + Humidity)
        var a504 = reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xA5, new byte[] { 0x00, 125, 125, 0x0A }, sender, 0x00, opt));
        Assert.AreEqual("A5-04-01", a504.ProfileId);
        StringAssert.Contains(a504.Summary, "20.0 °C");
        StringAssert.Contains(a504.Summary, "50.0 %");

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

        // 5. VLD profiles (D2-01, D2-05-00, D2-14-41, D2-32-00)
        var d201Payload = EepRegistry.BuildD201SetOutputPayload(channel: 1, outputPercent: 85);
        var d201 = reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xD2, d201Payload, sender), "D2-01-01");
        StringAssert.Contains(d201.Summary, "Ch 1");
        StringAssert.Contains(d201.Summary, "85%");

        StringAssert.Contains(reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xD2, new byte[] { 0x04, 50, 30, 0x00 }, sender), "D2-05-00").Summary, "Blinds Pos=50%");
        StringAssert.Contains(reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xD2, new byte[] { 128, 128, 100, 1, 127, 127, 127, 1 }, sender), "D2-14-41").Summary, "Magnet: Open");
        StringAssert.Contains(reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xD2, new byte[] { 0x00, 0x00, 0x64 }, sender), "D2-32-00").Summary, "10.0 A");

        // 6. UTE Teach-In auto-binds & builds response
        var uteReq = new byte[] { 0xA0, 0x01, 0x46, 0x00, 0x0F, 0x01, 0xD2 };
        var uteDecoded = reg.DecodeEsp3(Esp3Codec.CreateRadioErp1Packet(0xD4, uteReq, new byte[] { 0x05, 0x99, 0x88, 0x77 }));
        Assert.IsTrue(uteDecoded.IsTeachIn);
        Assert.AreEqual("D2-01-0F", uteDecoded.LearnedProfileId);

        var uteResp = EepRegistry.BuildUteResponsePayload(uteReq, accepted: true);
        Assert.AreEqual((byte)0x91, uteResp[0]);

        // 7. ERP2 telegram decoded seamlessly through the same EEP engine!
        var erp2A5 = Erp2Telegram.BuildEsp3Packet(Erp2TelegramType.FourBs, new byte[] { 0x05, 0xAA, 0xBB, 0xCC }, new byte[] { 0x00, 125, 125, 0x0A });
        var erp2Decoded = reg.DecodeEsp3(erp2A5);
        Assert.AreEqual("ERP2", erp2Decoded.Protocol);
        Assert.AreEqual("A5-04-01", erp2Decoded.ProfileId);
        StringAssert.Contains(erp2Decoded.Summary, "20.0 °C");
    }

    [TestMethod]
    public void Erp2ExtendedTelegram_RoundTripsOriginatorBeforeExtendedType_AndExtractsOptionalDataLength()
    {
        // EnOcean ERP2 Spec v1.0 Section 4.3:
        // Header: AddrCtrl=32-bit(001 << 5 = 0x20) | ExtHeader(0x10) | TelType=Extended(0x0F) => 0x3F
        // ExtendedHeader: Optional data length in bits 3..2 => 2 bytes (0b10 << 2 = 0x08)
        // OriginatorID (4B) comes BEFORE ExtendedTelegramType (1B)!
        byte[] originator = new byte[] { 0x05, 0x11, 0x22, 0x33 };
        byte extHeader = 0x08;
        byte extTelType = 0x21;
        byte[] payloadAndOpt = new byte[] { 0xAA, 0xBB, 0xCC, 0x11, 0x22 }; // payload=AA BB CC, optErp2=11 22

        var pkt = Erp2Telegram.BuildEsp3Packet(
            Erp2TelegramType.Extended,
            originator,
            payloadAndOpt,
            extendedHeader: extHeader,
            extendedTelegramType: extTelType);

        Assert.IsTrue(Erp2Telegram.TryParse(pkt, out var parsed));
        Assert.IsNotNull(parsed);
        Assert.AreEqual(Erp2TelegramType.Extended, parsed.TelegramType);
        Assert.IsTrue(parsed.HasExtendedHeader);
        Assert.AreEqual(extHeader, parsed.ExtendedHeader);
        Assert.AreEqual("05112233", parsed.OriginatorHex);
        Assert.AreEqual(extTelType, parsed.ExtendedTelegramType);
        CollectionAssert.AreEqual(new byte[] { 0xAA, 0xBB, 0xCC }, parsed.Payload);
        CollectionAssert.AreEqual(new byte[] { 0x11, 0x22 }, parsed.OptionalErp2Data);
    }

    [TestMethod]
    public void DecodeEsp3_NonRadioPackets_AndZeroPayloadErp1_DoNotEmitBogusSenderIds()
    {
        var reg = new EepRegistry();

        var versionResp = new Esp3Packet
        {
            PacketType = (byte)Esp3PacketType.Response,
            Data = new byte[33]
        };
        versionResp.Data[0] = 0x00;
        versionResp.Data[9] = 0x01;
        versionResp.Data[10] = 0x99;
        Assert.AreEqual(string.Empty, reg.DecodeEsp3(versionResp).SenderHex);

        var okResp = new Esp3Packet
        {
            PacketType = (byte)Esp3PacketType.Response,
            Data = new byte[] { 0x00 }
        };
        Assert.AreEqual(string.Empty, reg.DecodeEsp3(okResp).SenderHex);

        var evt = new Esp3Packet
        {
            PacketType = (byte)Esp3PacketType.Event,
            Data = new byte[] { (byte)Esp3EventCode.CoReady, 0x00 }
        };
        Assert.AreEqual(string.Empty, reg.DecodeEsp3(evt).SenderHex);

        var subTel = new Esp3Packet
        {
            PacketType = (byte)Esp3PacketType.RadioSubTel,
            Data = new byte[] { 0xF6, 0x30, 0x01, 0x02, 0x03, 0x04, 0x30 }
        };
        Assert.AreEqual(string.Empty, reg.DecodeEsp3(subTel).SenderHex);

        var cmd = Esp3CommandFactory.ReadVersion();
        Assert.AreEqual(string.Empty, reg.DecodeEsp3(cmd).SenderHex);

        // 6-byte RadioErp1 has zero payload bytes and must not parse as valid ERP1
        var shortErp1 = new Esp3Packet
        {
            PacketType = (byte)Esp3PacketType.RadioErp1,
            Data = new byte[] { 0xF6, 0x01, 0x02, 0x03, 0x04, 0x30 }
        };
        Assert.IsFalse(Erp1Telegram.TryParse(shortErp1, out _));
    }
}

